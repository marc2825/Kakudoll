"""Unit tests for the E0 reference (run: python3 -m unittest discover -s experiments/SkinningMath -p 'test_*.py').

Positive controls, negative controls, an independent per-vertex loop for the vectorised LBS, and the derived bounds.
"""
from __future__ import annotations

import sys
import unittest
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import scenes as sc  # noqa: E402
import skinning_math as sm  # noqa: E402

N = 256


def two_bone(rng, w, phi, s=1.0, hyp="H1"):
    rig = sc.make_rig(rng, root="HeadProxy")
    mesh = sc.make_mesh(rng, rig, N, weights="blend2", w=w)
    bk = sm.bake(rig, mesh, hyp)
    d = sc.random_deltas(rng, rig, N, 0.01)
    pose = sc.body_pose(rng)
    pose["Hair1"] = sm.rodrigues(rng.normal(size=3), phi)
    world, rot = rig.hierarchy.evaluate(pose=pose, scale={"Avatar": np.full(3, s)})
    fr = sm.skin(rig, mesh, world, rot, hypothesis=hyp)
    return rig, mesh, bk, d, fr, sm.Context(rig, mesh, bk, fr, d, c_true=np.full((N, 1), s))


class ReferenceTests(unittest.TestCase):
    def test_rotation_helpers(self):
        rng = np.random.default_rng(1)
        for _ in range(20):
            r = sm.random_rotation(rng)
            self.assertLess(np.abs(r.T @ r - np.eye(3)).max(), 1e-12)
            self.assertAlmostEqual(np.linalg.det(r), 1.0, places=12)
        self.assertLess(np.abs(sm.rodrigues([0, 0, 1], 90) @ [1, 0, 0] - [0, 1, 0]).max(), 1e-15)

    def test_vectorised_lbs_matches_loop(self):
        """Independent per-vertex loop (no einsum) for x_pre = sum_i w_i B_i P_i (p + e + D)."""
        rng = np.random.default_rng(2)
        rig = sc.make_rig(rng, arm_scale=100.0, rho=0.01)
        mesh = sc.make_mesh(rng, rig, 64, weights="blendk_random", bones=5)
        d = sc.random_deltas(rng, rig, 64, 0.01)
        world, rot = rig.hierarchy.evaluate(pose=sc.body_pose(rng), scale={"Avatar": np.full(3, 1.7)})
        fr = sm.skin(rig, mesh, world, rot)
        r0, bindposes = rig.bind()
        expected = np.zeros((64, 3))
        for j in range(64):
            acc = np.zeros(4)
            q = np.append(mesh.p[j] + mesh.e[j] + d[j], 1.0)
            for i, name in enumerate(rig.bone_names):
                if mesh.weights[j, i] != 0:
                    acc += mesh.weights[j, i] * (world[rig.hierarchy.index(name)] @ bindposes[i] @ q)
            expected[j] = acc[:3]
        self.assertLess(np.abs(sm.ground_truth(fr, d) - expected).max(), 1e-12)

    def test_bind_pose_identity(self):
        """At the bind pose every skin matrix equals the renderer's localToWorld (Unity bindpose convention)."""
        rng = np.random.default_rng(3)
        rig = sc.make_rig(rng, arm_scale=100.0, rho=100.0)
        mesh = sc.make_mesh(rng, rig, 32, weights="blendk_random", bones=4, expr_pos_m=0.0)
        world, rot = rig.hierarchy.evaluate()
        fr = sm.skin(rig, mesh, world, rot)
        r0, _ = rig.bind()
        expected = (r0 @ np.c_[mesh.p, np.ones(32)].T).T[:, :3]
        self.assertLess(np.abs(sm.ground_truth(fr, np.zeros((32, 3))) - expected).max(), 1e-9)

    def test_positive_control_zero_rotation(self):
        rng = np.random.default_rng(4)
        _, _, _, _, _, ctx = two_bone(rng, 0.5, 0.0)
        for m in ("s1", "s1_oracle_scale", "post_rest", "s2", "tbn", "tbn_scaled", "similarity", "s2_anchored"):
            self.assertLess(sm.evaluate(ctx, m).max(), 1e-12, m)

    def test_s1_exact_for_rigid_vertices(self):
        rng = np.random.default_rng(5)
        for arm, rho, root, hyp in ((1, 1, "Head", "H1"), (100, 100, "HeadProxy", "H1"), (100, 0.01, "Head", "H2")):
            rig = sc.make_rig(rng, arm_scale=arm, rho=rho, root=root)
            mesh = sc.make_mesh(rng, rig, N, weights="rigid", normal_len=(0.5, 2.0))
            bk = sm.bake(rig, mesh, hyp)
            d = sc.random_deltas(rng, rig, N, 0.01)
            for s in (1e-4, 0.5, 2.0):
                world, rot = rig.hierarchy.evaluate(pose=sc.body_pose(rng), scale={"Avatar": np.full(3, s)})
                ctx = sm.Context(rig, mesh, bk, sm.skin(rig, mesh, world, rot, hypothesis=hyp), d)
                self.assertLess(sm.evaluate(ctx, "s1").max(), 1e-12)

    def test_negative_controls(self):
        rng = np.random.default_rng(6)
        rig = sc.make_rig(rng, rho=100.0)
        mesh = sc.make_mesh(rng, rig, N, weights="rigid")
        bk = sm.bake(rig, mesh, "H1")
        d = sc.random_deltas(rng, rig, N, 0.01)
        world, rot = rig.hierarchy.evaluate(pose=sc.body_pose(rng), scale={"Avatar": np.full(3, 2.0)})
        ctx = sm.Context(rig, mesh, bk, sm.skin(rig, mesh, world, rot), d)
        self.assertGreater(sm.evaluate(ctx, "s1_no_sigma").max(), 1e-3)
        self.assertGreater(sm.evaluate(ctx, "s1_no_k").max(), 1e-3)
        # literal sketch: c_bind = 100 here, so the delta is applied ~100 times
        self.assertGreater(sm.evaluate(ctx, "fable_literal").max(), 0.5)

    def test_head_frame_bound_and_svd(self):
        rng = np.random.default_rng(7)
        for w, phi, s in ((0.3, 40.0, 2.0), (1.0, 75.0, 0.5)):
            _, mesh, bk, d, fr, ctx = two_bone(rng, w, phi, s)
            bound = s * w * 2 * np.sin(np.deg2rad(phi) / 2) * np.linalg.norm(d, axis=1).max()
            self.assertLessEqual(sm.evaluate(ctx, "s1_oracle_scale").max(), bound * (1 + 1e-12))
            self.assertLess(abs(sm.svd_worst(ctx, "s1_oracle_scale").max() - bound) / bound, 1e-9)
            self.assertLessEqual(sm.evaluate(ctx, "s1").max(), bound * (1 + 1e-9))

    def test_s2_exact_single_bone_and_second_order(self):
        rng = np.random.default_rng(8)
        _, _, _, _, _, ctx = two_bone(rng, 1.0, 50.0, 1.5)
        self.assertLess(sm.evaluate(ctx, "s2").max(), 1e-12)
        errs = []
        for phi in (1.0, 2.0, 4.0):
            r = np.random.default_rng(9)
            errs.append(sm.evaluate(two_bone(r, 0.5, phi)[-1], "s2").max())
        slope = np.polyfit(np.log([1, 2, 4]), np.log(errs), 1)[0]
        self.assertAlmostEqual(slope, 2.0, delta=0.05)

    def test_s2_analytic_worst_case(self):
        """f_max of the derived 2-bone formula bounds the per-vertex S2 error."""
        rng = np.random.default_rng(10)
        for w, phi in ((0.5, 30.0), (0.25, 60.0)):
            _, mesh, bk, d, fr, ctx = two_bone(rng, w, phi)
            bound = sm.s2_two_bone_fmax(w, phi) * np.linalg.norm(d, axis=1).max()
            self.assertLessEqual(sm.evaluate(ctx, "s2").max(), bound * (1 + 1e-9))

    def test_s2_anchored_exact(self):
        rng = np.random.default_rng(11)
        for w in (0.1, 0.5, 0.9):
            _, _, _, _, _, ctx = two_bone(rng, w, 60.0, 1.3)
            self.assertLess(sm.evaluate(ctx, "s2_anchored").max(), 1e-10)

    def test_s3_exact_and_failure_modes(self):
        rng = np.random.default_rng(12)
        rig = sc.make_rig(rng)
        mesh = sc.make_mesh(rng, rig, N, weights="blendk_random", bones=8)
        pose = sc.body_pose(rng)
        pose.update({h: sm.random_rotation(rng) for h in sc.HAIR})
        scale = {h: rng.uniform(0.3, 2, 3) * rng.choice([-1, 1], 3) for h in sc.HAIR}
        world, rot = rig.hierarchy.evaluate(pose=pose, scale=scale)
        lo, hi = sc.random_deltas(rng, rig, N, 0.02), sc.random_deltas(rng, rig, N, 0.02)
        s = rng.uniform(0, 1, N)
        self.assertLess(sm.s3_error(rig, mesh, world, rot, lo, hi, s).max(), 1e-12)
        self.assertGreater(sm.s3_error(rig, mesh, world, rot, lo, hi, s, p2="same-normalized").max(), 0.1)

    def test_scale_hypothesis_h2_needs_no_sigma(self):
        """Post-hoc finding recorded in the results: under H2 the avatar scale lives in the model matrix."""
        rng = np.random.default_rng(13)
        rig = sc.make_rig(rng, root="Head")
        mesh = sc.make_mesh(rng, rig, N, weights="rigid")
        bk = sm.bake(rig, mesh, "H2")
        d = sc.random_deltas(rng, rig, N, 0.01)
        world, rot = rig.hierarchy.evaluate(pose=sc.body_pose(rng), scale={"Avatar": np.full(3, 2.0)})
        ctx = sm.Context(rig, mesh, bk, sm.skin(rig, mesh, world, rot, hypothesis="H2"), d)
        self.assertLess(sm.evaluate(ctx, "s1_no_sigma").max(), 1e-12)
        self.assertLess(sm.evaluate(ctx, "s1").max(), 1e-12)


if __name__ == "__main__":
    unittest.main()
