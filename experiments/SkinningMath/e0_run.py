#!/usr/bin/env python3
"""E0 runner: S1 / S2 / S3 and comparators against the pre-skin LBS reference (NumPy, float64 unless stated).

Usage:  python3 experiments/SkinningMath/e0_run.py --output experiments/SkinningMath/results/<new-dir>
The output directory must not exist (saved results are never overwritten). Thresholds: PREREGISTRATION.md.
"""
from __future__ import annotations

import argparse
import csv
import hashlib
import json
import math
import platform
import sys
import time
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import scenes as sc  # noqa: E402
import skinning_math as sm  # noqa: E402
import svgplot  # noqa: E402

SEED = 20261126
N = 4096
EXACT = 1e-9        # H-A1, H-A2-1, H-A3-1
NEG = 1e-6          # negative controls must exceed this
STAT_KEYS = ["max", "mean", "rmse", "p95", "p99", "nonfinite"]


class Out:
    def __init__(self, root: Path):
        self.root = root
        self.tables: dict[str, list[dict]] = {}
        self.verdicts: list[dict] = []

    def row(self, table: str, **kw):
        self.tables.setdefault(table, []).append(kw)

    def verdict(self, hid: str, status: str, detail: str, **numbers):
        self.verdicts.append({"id": hid, "status": status, "detail": detail, **numbers})
        print(f"[{status}] {hid}: {detail}")

    def write(self):
        for name, rows in self.tables.items():
            keys = list(dict.fromkeys(k for r in rows for k in r))
            with open(self.root / f"{name}.csv", "w", newline="", encoding="utf-8") as f:
                w = csv.DictWriter(f, fieldnames=keys, lineterminator="\n")
                w.writeheader()
                for r in rows:
                    w.writerow({k: _cell(r.get(k, "")) for k in keys})


def _cell(v):
    if isinstance(v, float):
        return "nan" if math.isnan(v) else f"{v:.6g}"
    return v


def pose_with(rng, extra=None, body_deg=60.0):
    pose = sc.body_pose(rng, body_deg)
    pose.update(extra or {})
    return pose


def head_scale(frame, rig, world):
    """Exact object-space scale c(t) of the head-rigid set: |det G_head|^(1/3) (analysis only)."""
    _, bp = rig.bind()
    h = rig.bone_names.index(rig.head_bone)
    a = (world[rig.hierarchy.index(rig.head_bone)] @ bp[h])[:3, :3]
    g = np.linalg.inv(frame.m)[:3, :3] @ a
    return abs(np.linalg.det(g)) ** (1 / 3), a, g


# ------------------------------------------------------------------------------------------------ suite 1: S1


def suite_s1(out: Out, rng):
    methods = ["naive", "s1", "s1_no_sigma", "s1_no_k", "fable_literal", "post_rest", "s2", "tbn", "tbn_scaled"]
    agg: dict[tuple, dict] = {}
    for scene in range(8):
        for arm in (1.0, 100.0):
            for rho in (0.01, 1.0, 100.0):
                for root in ("Head", "HeadProxy"):
                    for hyp in ("H1", "H2"):
                        rig = sc.make_rig(rng, arm_scale=arm, rho=rho, root=root)
                        mesh = sc.make_mesh(rng, rig, N, weights="rigid")
                        bk = sm.bake(rig, mesh, hyp)
                        d = sc.random_deltas(rng, rig, N, 0.010)
                        for _ in range(3):
                            pose = pose_with(rng)
                            for s in (1e-4, 0.5, 1.0, 2.0):
                                world, rot = rig.hierarchy.evaluate(pose=pose, scale={"Avatar": np.full(3, s)})
                                fr = sm.skin(rig, mesh, world, rot, hypothesis=hyp)
                                ctx = sm.Context(rig, mesh, bk, fr, d)
                                ref = sm.ground_truth(fr, d)
                                for m in methods:
                                    e = sm.evaluate(ctx, m, reference=ref)
                                    key = (m, arm, rho, root, hyp, s)
                                    a = agg.setdefault(key, {"max": 0.0, "sum_mean": 0.0, "p99": 0.0, "n": 0,
                                                             "c_bind": bk.c_bind})
                                    a["max"] = max(a["max"], float(e.max()))
                                    a["p99"] = max(a["p99"], float(np.percentile(e, 99)))
                                    a["sum_mean"] += float(e.mean())
                                    a["n"] += 1
    for (m, arm, rho, root, hyp, s), a in sorted(agg.items(), key=lambda kv: kv[0]):
        out.row("s1_exactness", method=m, armature_scale=arm, renderer_bind_scale=rho, root_bone=root,
                model_hypothesis=hyp, avatar_scale=s, c_bind_last=a["c_bind"], evaluations=a["n"],
                max_error_m=a["max"], mean_error_m=a["sum_mean"] / a["n"], p99_error_m=a["p99"])

    def worst(method, pred=lambda k: True):
        return max(a["max"] for k, a in agg.items() if k[0] == method and pred(k))

    def least(method, pred):
        return min(a["max"] for k, a in agg.items() if k[0] == method and pred(k))

    w = worst("s1")
    out.verdict("H-A1", "PASS" if w <= EXACT else "FAIL",
                f"S1 max error over {sum(a['n'] for k, a in agg.items() if k[0] == 's1')} rigid evaluations = {w:.3e} m",
                max_error_m=w)
    ns = least("s1_no_sigma", lambda k: k[5] != 1.0)
    out.verdict("H-A1-n1", "PASS" if ns > NEG else "FAIL",
                f"no-sigma control: smallest per-condition max error with s != 1 = {ns:.3e} m", min_max_error_m=ns)
    ns_h1 = least("s1_no_sigma", lambda k: k[5] != 1.0 and k[4] == "H1")
    ns_h2 = worst("s1_no_sigma", lambda k: k[4] == "H2")
    out.verdict("H-A1-n1-posthoc", "RECORDED (post-hoc split)",
                f"no-sigma control by model hypothesis: H1 smallest max error (s != 1) = {ns_h1:.3e} m; H2 largest max error "
                f"= {ns_h2:.3e} m (under H2 the avatar scale is in the model matrix, so no runtime sigma is needed)",
                h1_min_m=ns_h1, h2_max_m=ns_h2)
    nk = least("s1_no_k", lambda k: k[5] >= 0.5)
    out.verdict("H-A1-n2", "PASS" if nk > NEG else "FAIL",
                f"no-K control (axis-misaligned rest): smallest per-condition max error (s >= 0.5) = {nk:.3e} m",
                min_max_error_m=nk)
    fl_bad = least("fable_literal", lambda k: abs(agg[k]["c_bind"] - 1) > 1e-6 and k[5] >= 0.5)
    fl_ok = worst("fable_literal", lambda k: abs(agg[k]["c_bind"] - 1) < 1e-9)
    status = "AS PREDICTED" if fl_bad > NEG and fl_ok <= EXACT else "NOT AS PREDICTED"
    out.verdict("H-A1-F", status,
                f"literal sketch: exact when c_bind = 1 (max {fl_ok:.3e} m); with c_bind != 1 smallest max error "
                f"{fl_bad:.3e} m (10 mm delta)", exact_case_max_m=fl_ok, bad_case_min_m=fl_bad)

    # non-unit bind normals: dividing by |n_bind| matters
    rig = sc.make_rig(rng)
    mesh = sc.make_mesh(rng, rig, N, weights="rigid", normal_len=(0.5, 2.0), tangent_len=(0.5, 2.0))
    bk = sm.bake(rig, mesh)
    d = sc.random_deltas(rng, rig, N, 0.010)
    world, rot = rig.hierarchy.evaluate(pose=pose_with(rng), scale={"Avatar": np.full(3, 2.0)})
    fr = sm.skin(rig, mesh, world, rot)
    ctx = sm.Context(rig, mesh, bk, fr, d)
    for m in ("s1", "s1_raw_len", "s2", "tbn_scaled"):
        e = sm.evaluate(ctx, m)
        out.row("s1_nonunit_inputs", method=m, **sm.stats(e))


# ------------------------------------------------------------------------------------------------ suite 2: 2 bones


def two_bone_case(rng, rig, w, phi, axis_mode, s, dmag=0.010, extra_pose=None):
    mesh = sc.make_mesh(rng, rig, N, weights="blend2", w=w)
    bk = sm.bake(rig, mesh)
    d = sc.random_deltas(rng, rig, N, dmag)
    axis = sc.hair_axis(rng, axis_mode)
    pose = pose_with(rng, {"Hair1": sm.rodrigues(axis, phi)} if phi > 0 else {})
    if extra_pose:
        pose.update(extra_pose)
    world, rot = rig.hierarchy.evaluate(pose=pose, scale={"Avatar": np.full(3, s)})
    fr = sm.skin(rig, mesh, world, rot)
    c, a_head, g_head = head_scale(fr, rig, world)
    ctx = sm.Context(rig, mesh, bk, fr, d, c_true=np.full((N, 1), c))
    return mesh, bk, d, fr, ctx, world, rot, c


def relative_axis(rig, world, fr):
    _, bp = rig.bind()
    minv = np.linalg.inv(fr.m)[:3, :3]
    gh = minv @ (world[rig.hierarchy.index("Head")] @ bp[rig.bone_names.index("Head")])[:3, :3]
    gr = minv @ (world[rig.hierarchy.index("Hair1")] @ bp[rig.bone_names.index("Hair1")])[:3, :3]
    rel = np.linalg.solve(gh, gr)
    rel = sm.polar_rotation(rel)
    ang = np.arccos(np.clip((np.trace(rel) - 1) / 2, -1, 1))
    if ang < 1e-12:
        return np.array([0, 0, 1.0]), 0.0
    ax = np.array([rel[2, 1] - rel[1, 2], rel[0, 2] - rel[2, 0], rel[1, 0] - rel[0, 1]]) / (2 * np.sin(ang))
    return ax / np.linalg.norm(ax), float(np.degrees(ang))


TWO_BONE_METHODS = ["naive", "s1", "s1_oracle_scale", "post_rest", "s2", "tbn", "tbn_scaled", "similarity",
                    "s2_anchored"]


def suite_two_bone(out: Out, rng):
    rig = sc.make_rig(rng, root="HeadProxy")
    worst = {"hf_ratio": 0.0, "hf_oracle_svd_rel": 0.0, "mask_ratio": 0.0, "s2_pred_rel": 0.0, "s2_nt_comp": 0.0,
             "s2_single": 0.0, "fable_bound_violation": 0.0, "s3": 0.0, "anchored": 0.0}
    s2_vs_tbn = []
    for w in (0.25, 0.5, 0.75, 1.0, None):
        for phi in (0, 5, 10, 20, 30, 45, 60, 90):
            for axis_mode in ("x", "y", "z", "random"):
                for s in (0.5, 1.0, 2.0):
                    mesh, bk, d, fr, ctx, world, rot, c = two_bone_case(rng, rig, w, phi, axis_mode, s)
                    ref = sm.ground_truth(fr, d)
                    wv = 1.0 - mesh.weights[:, bk.head_col]
                    dl = np.linalg.norm(d, axis=1)
                    rel = 2 * np.sin(np.deg2rad(phi) / 2)
                    hf_bound = float(np.max(c * wv * rel * dl))
                    fable_bound = float(np.max(wv) * rel * 0.010)
                    s2_bound = float(c * dl.max() * max(sm.s2_two_bone_fmax(float(x), phi, 2001)
                                                       for x in (np.linspace(0, 1, 21) if w is None else [w])))
                    res = {}
                    for m in TWO_BONE_METHODS:
                        e = sm.evaluate(ctx, m, reference=ref)
                        res[m] = e
                        st = sm.stats(e)
                        bound = {"s1": hf_bound, "s1_oracle_scale": hf_bound, "s2": s2_bound}.get(m, float("nan"))
                        svd = float(sm.svd_worst(ctx, m).max()) if m in ("naive", "s1", "s1_oracle_scale", "post_rest",
                                                                         "s2", "tbn", "tbn_scaled") else float("nan")
                        out.row("two_bone_sweep", weight="random" if w is None else w, phi_deg=phi, axis=axis_mode,
                                avatar_scale=s, method=m, **st, analytic_bound_m=bound, svd_worst_m=svd,
                                fable_literal_bound_m=fable_bound if m in ("s1", "s1_oracle_scale") else float("nan"))
                    # masked S1 against both references
                    r = 1.0 - wv
                    ref_mask = sm.ground_truth(fr, r[:, None] * d)
                    em_mask = sm.evaluate(ctx, "s1_masked", reference=ref_mask)
                    em_auth = sm.evaluate(ctx, "s1_masked", reference=ref)
                    mask_bound = float(np.max(c * r * (1 - r) * rel * dl))
                    out.row("two_bone_masked", weight="random" if w is None else w, phi_deg=phi, axis=axis_mode,
                            avatar_scale=s, max_vs_masked_ref_m=float(em_mask.max()),
                            max_vs_authored_ref_m=float(em_auth.max()), mean_vs_authored_ref_m=float(em_auth.mean()),
                            bound_vs_masked_ref_m=mask_bound)
                    if mask_bound > 0:
                        worst["mask_ratio"] = max(worst["mask_ratio"], float(em_mask.max()) / mask_bound)
                    elif em_mask.max() > EXACT:
                        worst["mask_ratio"] = float("inf")
                    # H-A1-b
                    if hf_bound > 0:
                        worst["hf_ratio"] = max(worst["hf_ratio"], float(res["s1"].max()) / hf_bound,
                                                float(res["s1_oracle_scale"].max()) / hf_bound)
                        if w is not None:
                            svd_o = float(sm.svd_worst(ctx, "s1_oracle_scale").max())
                            worst["hf_oracle_svd_rel"] = max(worst["hf_oracle_svd_rel"], abs(svd_o - hf_bound) / hf_bound)
                        worst["fable_bound_violation"] = max(worst["fable_bound_violation"],
                                                             float(res["s1"].max()) / fable_bound)
                    # H-A2-4 per-vertex analytic prediction of the S2 error
                    ax, ang = relative_axis(rig, world, fr)
                    b = np.cross(mesh.n, mesh.t)
                    bh = b / np.linalg.norm(b, axis=1, keepdims=True)
                    chi = np.arccos(np.clip(np.abs(bh @ ax), 0, 1))
                    coef, _ = sm.s2_coefficients(mesh.n, mesh.t, d)
                    rho_v = np.abs((1 - wv) + wv * np.exp(1j * np.deg2rad(ang)))
                    f = sm.s2_two_bone_f(chi, rho_v)
                    pred = c * np.abs(coef[:, 2]) * np.linalg.norm(b, axis=1) * f
                    denom = np.maximum(res["s2"], 1e-15)
                    mask = res["s2"] > 1e-12
                    if mask.any():
                        worst["s2_pred_rel"] = max(worst["s2_pred_rel"], float(np.max(np.abs(pred[mask] - res["s2"][mask]) / denom[mask])))
                        worst["s2_pred_abs"] = max(worst.get("s2_pred_abs", 0.0), float(np.max(np.abs(pred - res["s2"]))))
                    # preregistered form: per-vertex SVD worst case of the S2 error operator vs c |b| f(chi) |row_beta|
                    inv_basis = np.linalg.inv(np.stack([mesh.t, mesh.n, b], axis=2))
                    beta_row = np.linalg.norm(inv_basis[:, 2, :], axis=1)
                    svd_unit = sm.svd_worst(ctx, "s2") / np.linalg.norm(d, axis=1)
                    pred_unit = c * np.linalg.norm(b, axis=1) * f * beta_row
                    m2 = pred_unit > 1e-12
                    if m2.any():
                        worst["s2_svd_rel"] = max(worst.get("s2_svd_rel", 0.0),
                                                  float(np.max(np.abs(svd_unit[m2] - pred_unit[m2]) / pred_unit[m2])))
                    # H-A2-2: the t- and n-parts of D (alpha, gamma) are carried exactly; only the beta term errs
                    d_tn = coef[:, 0:1] * mesh.t + coef[:, 1:2] * mesh.n
                    ctx_tn = sm.Context(rig, mesh, bk, fr, d_tn, c_true=ctx.c_true)
                    e_tn = sm.evaluate(ctx_tn, "s2")
                    worst["s2_nt_comp"] = max(worst["s2_nt_comp"], float(e_tn.max()) / (c * float(dl.max())))
                    if w == 1.0:
                        worst["s2_single"] = max(worst["s2_single"], float(res["s2"].max()), float(res["tbn_scaled"].max()))
                    worst["anchored"] = max(worst["anchored"], float(res["s2_anchored"].max()))
                    # S3 with random interval endpoints
                    d_lo = sc.random_deltas(rng, rig, N, 0.010)
                    d_hi = sc.random_deltas(rng, rig, N, 0.010)
                    sv = rng.uniform(0, 1, N)
                    e3 = sm.s3_error(rig, mesh, world, rot, d_lo, d_hi, sv)
                    worst["s3"] = max(worst["s3"], float(e3.max()))
                    out.row("two_bone_sweep", weight="random" if w is None else w, phi_deg=phi, axis=axis_mode,
                            avatar_scale=s, method="s3", **sm.stats(e3), analytic_bound_m=0.0, svd_worst_m=float("nan"),
                            fable_literal_bound_m=float("nan"))
                    if phi > 0:
                        s2_vs_tbn.append((float(res["s2"].max()), float(res["tbn_scaled"].max()), float(res["tbn"].max())))
    out.verdict("H-A1-b", "PASS" if worst["hf_ratio"] <= 1 + 1e-9 and worst["hf_oracle_svd_rel"] <= 1e-6 else "FAIL",
                f"Head-frame error / (c*w*2sin(phi/2)*|D|) max = {worst['hf_ratio']:.9f}; SVD vs bound rel diff "
                f"{worst['hf_oracle_svd_rel']:.2e}", ratio=worst["hf_ratio"], svd_rel=worst["hf_oracle_svd_rel"])
    out.verdict("H-A1-b-fable", "AS PREDICTED" if worst["fable_bound_violation"] > 1.01 else "NOT AS PREDICTED",
                f"measured S1 error / literal bound w*2sin(phi/2)*10mm reaches {worst['fable_bound_violation']:.3f} "
                "(> 1 means the literal bound omits the avatar scale)", ratio=worst["fable_bound_violation"])
    out.verdict("H-A1-m", "AS PREDICTED" if worst["mask_ratio"] <= 1 + 1e-9 else "NOT AS PREDICTED",
                f"masked S1 vs masked reference / r(1-r)2sin(phi/2)|D| max = {worst['mask_ratio']:.9f}; errors against "
                "the authored reference are in two_bone_masked.csv", ratio=worst["mask_ratio"])
    out.verdict("H-A2-1", "PASS" if worst["s2_single"] <= EXACT else "FAIL",
                f"single-bone (w = 1) S2 / TBN-scaled max error = {worst['s2_single']:.3e} m", max_error_m=worst["s2_single"])
    out.verdict("H-A2-2", "PASS" if worst["s2_nt_comp"] <= 1e-12 else "FAIL",
                f"S2 error components along t' and n' (relative to c|D|) max = {worst['s2_nt_comp']:.3e}",
                rel=worst["s2_nt_comp"])
    out.verdict("H-A2-4", "PASS" if worst.get("s2_svd_rel", 1.0) <= 1e-6 else "FAIL",
                f"per-vertex SVD worst case of the S2 error operator vs analytic c|b| f(chi, rho) |beta row|: max relative "
                f"diff = {worst.get('s2_svd_rel', float('nan')):.3e}. (First implementation compared per-vertex errors "
                f"instead: max relative diff {worst['s2_pred_rel']:.3e}, max absolute diff {worst.get('s2_pred_abs', float('nan')):.3e} m; "
                "relative noise is dominated by vertices with tiny |beta|.)",
                rel_svd=worst.get("s2_svd_rel"), rel_error_compare=worst["s2_pred_rel"], abs_error_compare_m=worst.get("s2_pred_abs"))
    better = sum(1 for a, b, _ in s2_vs_tbn if a <= b)
    ratio = [a / b for a, b, _ in s2_vs_tbn if b > 0]
    out.verdict("H-A2-5", "RECORDED",
                f"S2 max error <= TBN-scaled max error in {better}/{len(s2_vs_tbn)} blended configs; S2/TBN-scaled ratio "
                f"median {np.median(ratio):.3f}, range {min(ratio):.3f}-{max(ratio):.3f}",
                s2_better=better, configs=len(s2_vs_tbn), ratio_median=float(np.median(ratio)))
    out.verdict("H-A3-1a", "PASS" if worst["s3"] <= EXACT else "FAIL",
                f"S3 max error over the 2-bone sweep = {worst['s3']:.3e} m", max_error_m=worst["s3"])
    out.verdict("H-D1-anchored", "RECORDED",
                f"S2-A (anchored 2-bone inversion) max error over the 2-bone sweep = {worst['anchored']:.3e} m",
                max_error_m=worst["anchored"])


def suite_second_order(out: Out, rng):
    rig = sc.make_rig(rng, root="HeadProxy")
    data = {m: [] for m in ("s2", "tbn_scaled", "similarity", "s1")}
    for phi in (0.25, 0.5, 1, 2, 3, 4, 5, 10, 20):
        vals = {m: 0.0 for m in data}
        for rep in range(4):
            mesh, bk, d, fr, ctx, world, rot, c = two_bone_case(rng, rig, 0.5, phi, "random", 1.0)
            for m in data:
                vals[m] = max(vals[m], float(sm.evaluate(ctx, m).max()))
        for m in data:
            data[m].append((phi, vals[m]))
            out.row("second_order", phi_deg=phi, method=m, max_error_m=vals[m])
    slopes = {}
    for m, pts in data.items():
        xs = np.log([p for p, _ in pts if 1 <= p <= 5])
        ys = np.log([v for p, v in pts if 1 <= p <= 5])
        slopes[m] = float(np.polyfit(xs, ys, 1)[0])
    out.verdict("H-A2-3", "PASS" if abs(slopes["s2"] - 2) <= 0.1 else "FAIL",
                f"log-log slope over 1-5 deg: S2 {slopes['s2']:.3f}, TBN-scaled {slopes['tbn_scaled']:.3f}, "
                f"similarity {slopes['similarity']:.3f}, Head-frame {slopes['s1']:.3f}", **{f"slope_{k}": v for k, v in slopes.items()})
    return data


def suite_k_bones(out: Out, rng):
    rig = sc.make_rig(rng, root="HeadProxy")
    for k in (1, 2, 4, 8):
        for mode in ("blendk_equal", "blendk_random", "hair_chain_random"):
            if mode == "hair_chain_random" and k < 2:
                continue
            for phi in (10, 30, 60):
                kk = min(k, 7) if mode == "hair_chain_random" else k
                mesh = sc.make_mesh(rng, rig, N, weights=mode, bones=kk)
                bk = sm.bake(rig, mesh)
                d = sc.random_deltas(rng, rig, N, 0.010)
                extra = {h: sm.rodrigues(rng.normal(size=3), phi) for h in sc.HAIR}
                world, rot = rig.hierarchy.evaluate(pose=pose_with(rng, extra))
                fr = sm.skin(rig, mesh, world, rot)
                c, _, _ = head_scale(fr, rig, world)
                ctx = sm.Context(rig, mesh, bk, fr, d, c_true=np.full((N, 1), c))
                ref = sm.ground_truth(fr, d)
                for m in ("naive", "s1", "s1_masked", "s2", "tbn_scaled", "similarity", "s2_anchored"):
                    out.row("k_bones", bones=kk, weights=mode, phi_deg=phi, method=m, **sm.stats(sm.evaluate(ctx, m, reference=ref)))
                e3 = sm.s3_error(rig, mesh, world, rot, sc.random_deltas(rng, rig, N, 0.01),
                                 sc.random_deltas(rng, rig, N, 0.01), rng.uniform(0, 1, N))
                out.row("k_bones", bones=kk, weights=mode, phi_deg=phi, method="s3", **sm.stats(e3))


def suite_delta_magnitude(out: Out, rng):
    rig = sc.make_rig(rng, root="HeadProxy")
    for dmag in (0.001, 0.005, 0.010, 0.020):
        mesh, bk, d, fr, ctx, *_ = two_bone_case(rng, rig, 0.5, 30, "random", 1.0, dmag=dmag)
        for m in ("s1", "s2", "tbn_scaled"):
            out.row("delta_magnitude", delta_mm=dmag * 1000, method=m, **sm.stats(sm.evaluate(ctx, m)))


# ------------------------------------------------------------------------------------------------ suite 3: edge cases


def suite_edges(out: Out, rng):
    rig = sc.make_rig(rng, root="HeadProxy")
    # (a) basis degeneracy, single moving bone (rotation only): float64 and float32 shader emulation
    for ang in (90, 30, 10, 1, 0.1, 0.01, 0.0):
        mesh = sc.make_mesh(rng, rig, N, weights="single_hair", nt_angle_deg=ang)
        bk = sm.bake(rig, mesh)
        d = sc.random_deltas(rng, rig, N, 0.010)
        world, rot = rig.hierarchy.evaluate(pose=pose_with(rng, {"Hair1": sm.rodrigues([1, 2, 3], 30)}),
                                            scale={"Avatar": np.full(3, 2.0)})
        fr = sm.skin(rig, mesh, world, rot)
        ctx = sm.Context(rig, mesh, bk, fr, d)
        cond = np.linalg.cond(np.stack([mesh.t, mesh.n, np.cross(mesh.n, mesh.t)], axis=2))
        with np.errstate(all="ignore"):
            try:
                e64 = sm.evaluate(ctx, "s2")
            except np.linalg.LinAlgError:
                e64 = np.full(N, np.nan)
            e32 = s2_float32(mesh, fr, d)
        out.row("s2_degenerate_basis", nt_angle_deg=ang, cond_max=float(np.max(cond)) if np.all(np.isfinite(cond)) else float("inf"),
                f64_max_m=float(np.nanmax(e64)) if np.isfinite(e64).any() else float("nan"),
                f64_nonfinite=int((~np.isfinite(e64)).sum()), f32_max_m=float(np.nanmax(e32)) if np.isfinite(e32).any() else float("nan"),
                f32_nonfinite=int((~np.isfinite(e32)).sum()), tbn_scaled_max_m=float(np.nanmax(sm.evaluate(ctx, "tbn_scaled"))) if ang > 0 else float("nan"))
    # (b) tangent.w mismatch
    mesh = sc.make_mesh(rng, rig, N, weights="single_hair")
    bk = sm.bake(rig, mesh)
    d = sc.random_deltas(rng, rig, N, 0.010)
    world, rot = rig.hierarchy.evaluate(pose=pose_with(rng, {"Hair1": sm.rodrigues([0, 1, 0], 20)}))
    fr = sm.skin(rig, mesh, world, rot)
    ctx = sm.Context(rig, mesh, bk, fr, d)
    for m in ("s2", "s2_tw_mismatch"):
        e = sm.evaluate(ctx, m)
        neg = mesh.tw < 0
        out.row("s2_tangent_w", method=m, max_all_m=float(e.max()), max_w_negative_m=float(e[neg].max()),
                max_w_positive_m=float(e[~neg].max()))
    # (c) expression normal / tangent deltas
    for weights, phi in (("rigid", 0), ("single_hair", 30), ("blend2", 30)):
        for en in (0.0, 0.05, 0.2, 0.5):
            for et in (0.0, 0.2):
                mesh = sc.make_mesh(rng, rig, N, weights=weights, w=0.5, expr_normal=en, expr_tangent=et)
                bk = sm.bake(rig, mesh)
                d = sc.random_deltas(rng, rig, N, 0.010)
                world, rot = rig.hierarchy.evaluate(pose=pose_with(rng, {"Hair1": sm.rodrigues([1, 0, 1], phi)}),
                                                    scale={"Avatar": np.full(3, 1.5)})
                fr = sm.skin(rig, mesh, world, rot)
                c, _, _ = head_scale(fr, rig, world)
                ctx = sm.Context(rig, mesh, bk, fr, d, c_true=np.full((N, 1), c))
                ref = sm.ground_truth(fr, d)
                for m in ("s1", "s1_oracle_scale", "s2", "tbn_scaled", "s2_anchored"):
                    out.row("expression_attribute_deltas", weights=weights, phi_deg=phi, normal_delta=en, tangent_delta=et,
                            method=m, **sm.stats(sm.evaluate(ctx, m, reference=ref)))
                for zero in (True, False):
                    e3 = sm.s3_error(rig, mesh, world, rot, sc.random_deltas(rng, rig, N, 0.01),
                                     sc.random_deltas(rng, rig, N, 0.01), rng.uniform(0, 1, N), zero_tangent_morph=zero)
                    out.row("expression_attribute_deltas", weights=weights, phi_deg=phi, normal_delta=en, tangent_delta=et,
                            method="s3" + ("_zeroed_tangent_morph" if zero else "_keeps_tangent_morph"), **sm.stats(e3))
    # (d) non-uniform and negative runtime scale (counterexamples)
    for label, sv in (("nonuniform_avatar(1,1.5,0.7)", (1, 1.5, 0.7)), ("negative_avatar(-1,1,1)", (-1, 1, 1))):
        for weights in ("rigid", "single_hair"):
            mesh = sc.make_mesh(rng, rig, N, weights=weights)
            bk = sm.bake(rig, mesh)
            d = sc.random_deltas(rng, rig, N, 0.010)
            world, rot = rig.hierarchy.evaluate(pose=pose_with(rng, {"Hair1": sm.rodrigues([1, 1, 0], 20)}),
                                                scale={"Avatar": np.array(sv, float)})
            fr = sm.skin(rig, mesh, world, rot)
            ctx = sm.Context(rig, mesh, bk, fr, d)
            for m in ("s1", "s2", "tbn_scaled"):
                out.row("scale_counterexamples", condition=label, weights=weights, method=m, **sm.stats(sm.evaluate(ctx, m)))
            e3 = sm.s3_error(rig, mesh, world, rot, sc.random_deltas(rng, rig, N, 0.01), sc.random_deltas(rng, rig, N, 0.01),
                             rng.uniform(0, 1, N))
            out.row("scale_counterexamples", condition=label, weights=weights, method="s3", **sm.stats(e3))
    # (e) scale towards 0 (Head Chop like) in float32 shader emulation
    for s in (1e-2, 1e-4, 1e-8, 1e-20, 1e-30, 0.0):
        mesh = sc.make_mesh(rng, rig, N, weights="rigid")
        bk = sm.bake(rig, mesh)
        d = sc.random_deltas(rng, rig, N, 0.010)
        world, rot = rig.hierarchy.evaluate(pose=pose_with(rng), scale={"Head": np.full(3, s)})
        fr = sm.skin(rig, mesh, world, rot)
        ref = sm.ground_truth(fr, d)
        r32 = shader_float32(mesh, bk, fr, d)
        for m, delta in r32.items():
            approx = sm.world_of(fr, delta.astype(np.float64))
            e = np.linalg.norm(approx - ref, axis=1)
            out.row("head_scale_to_zero_f32", head_scale=s, method=m, max_error_m=float(np.nanmax(e)) if np.isfinite(e).any() else float("nan"),
                    nonfinite=int((~np.isfinite(delta)).any(axis=1).sum()))


def s2_float32(mesh, fr, d):
    """S2 evaluated in float32 like a shader (coefficients baked in float32)."""
    f = np.float32
    with np.errstate(all="ignore"):
        try:
            coef, _ = sm.s2_coefficients(mesh.n, mesh.t, d)
        except np.linalg.LinAlgError:
            return np.full(mesh.count, np.nan)
        b_len = np.linalg.norm(np.cross(mesh.n, mesh.t), axis=1).astype(f)
        n1, t1 = fr.n.astype(f), fr.t.astype(f)
        bs = np.cross(n1, t1)
        sig = np.sqrt(np.linalg.norm(bs, axis=1) / b_len)
        c = coef.astype(f)
        delta = c[:, 0:1] * t1 + c[:, 1:2] * n1 + c[:, 2:3] * bs / sig[:, None]
        exact = np.einsum("nij,nj->ni", fr.g, d)
        return np.linalg.norm(delta.astype(np.float64) - exact, axis=1)


def shader_float32(mesh, bk, fr, d):
    """float32 emulation of S1 and S2 (unguarded and guarded) for the Head Chop scale sweep."""
    f = np.float32
    out = {}
    with np.errstate(all="ignore"):
        n1, t1 = fr.n.astype(f), fr.t.astype(f)
        baked = (d @ bk.q.T / bk.n_len[:, None]).astype(f)
        out["s1"] = np.linalg.norm(n1, axis=1)[:, None] * baked
        coef, b = sm.s2_coefficients(mesh.n, mesh.t, d)
        c = coef.astype(f)
        bs = np.cross(n1, t1)
        bl = np.linalg.norm(bs, axis=1)
        sig = np.sqrt(bl / np.linalg.norm(b, axis=1).astype(f))
        out["s2_unguarded"] = c[:, 0:1] * t1 + c[:, 1:2] * n1 + c[:, 2:3] * bs / sig[:, None]
        # guard: rsqrt with a floor, and drop the cross term when the frame has collapsed
        tiny = f(1e-30)
        safe = bl > tiny
        inv = np.where(safe, 1.0 / np.sqrt(np.maximum(bl, tiny)), f(0)).astype(f)
        out["s2_guarded"] = c[:, 0:1] * t1 + c[:, 1:2] * n1 + c[:, 2:3] * bs * (inv * np.sqrt(np.linalg.norm(b, axis=1)).astype(f))[:, None]
    return out


# ------------------------------------------------------------------------------------------------ suite 4: P2 / sigma


def suite_p2(out: Out, rng):
    rig = sc.make_rig(rng, root="HeadProxy")
    cases = (("rigid", 0, None), ("blend2", 30, 0.5), ("single_hair", 30, None))
    for weights, phi, w in cases:
        mesh = sc.make_mesh(rng, rig, N, weights=weights, w=w)
        bk = sm.bake(rig, mesh)
        d = sc.random_deltas(rng, rig, N, 0.010)
        pose = pose_with(rng, {"Hair1": sm.rodrigues([0, 1, 1], phi)})
        for s in (1.0, 2.0):
            world, rot = rig.hierarchy.evaluate(pose=pose, scale={"Avatar": np.full(3, s)})
            for p2 in ("same", "same-normalized", "invT", "invT-normalized"):
                fr = sm.skin(rig, mesh, world, rot, p2=p2)
                ctx = sm.Context(rig, mesh, bk, fr, d)
                for m in ("s1", "s2", "tbn_scaled"):
                    out.row("p2_hypotheses", weights=weights, phi_deg=phi, avatar_scale=s, p2=p2, method=m,
                            **sm.stats(sm.evaluate(ctx, m)))
                e3 = sm.s3_error(rig, mesh, world, rot, sc.random_deltas(rng, rig, N, 0.01),
                                 sc.random_deltas(rng, rig, N, 0.01), rng.uniform(0, 1, N), p2=p2)
                out.row("p2_hypotheses", weights=weights, phi_deg=phi, avatar_scale=s, p2=p2, method="s3", **sm.stats(e3))
    # sigma estimators for S1 (rigid vertices), with expression attribute deltas and a P2 = normalised fallback
    rows = []
    conditions = [(0.0, 0.0, 0.0, 0.0, 1.0), (0.0, 0.0, 0.003, 0.0, 1.0), (0.05, 0.0, 0.003, 0.0, 1.0),
                  (0.2, 0.0, 0.003, 0.0, 1.0), (0.2, 0.2, 0.003, 0.0, 1.0), (0.0, 0.2, 0.003, 0.0, 1.0)]
    for rot_deg in (5.0, 20.0, 45.0):
        for ew in (0.5, 1.0):
            conditions.append((0.0, 0.0, 0.003, rot_deg, ew))
    for en, et, epos, rot_deg, ew in conditions:
        mesh = sc.make_mesh(rng, rig, N, weights="rigid", expr_normal=en, expr_tangent=et, expr_pos_m=epos,
                            expr_frame_rot_deg=rot_deg)
        bk = sm.bake(rig, mesh)
        d = sc.random_deltas(rng, rig, N, 0.010)
        world0, rot0 = rig.hierarchy.evaluate()
        y_rest = sm.skin(rig, mesh, world0, rot0, expression=0.0).y
        world, rot = rig.hierarchy.evaluate(pose=pose_with(rng), scale={"Avatar": np.full(3, 2.0)})
        fr = sm.skin(rig, mesh, world, rot, expression=ew)
        c, _, _ = head_scale(fr, rig, world)
        ctx = sm.Context(rig, mesh, bk, fr, d)
        ref = sm.ground_truth(fr, d)
        for name, sig in sm.sigma_estimates(ctx, y_rest).items():
            delta = sig[:, None] * (d @ bk.q.T)
            e = np.linalg.norm(sm.world_of(fr, delta) - ref, axis=1)
            out.row("s1_sigma_estimators", normal_delta=en, tangent_delta=et, expression_position_m=epos,
                    frame_rotation_deg=rot_deg, expression_weight=ew, estimator=name,
                    sigma_rel_error_max=float(np.max(np.abs(sig / c - 1))), **sm.stats(e))
            rows.append((en, et, epos, rot_deg, ew, name, float(e.max())))
        for m in ("s2", "tbn_scaled"):
            if rot_deg > 0:
                out.row("expression_frame_rotation", frame_rotation_deg=rot_deg, expression_weight=ew, method=m,
                        **sm.stats(sm.evaluate(ctx, m, reference=ref)))
    return rows


# ------------------------------------------------------------------------------------------------ suite 5: S3


def suite_s3(out: Out, rng):
    rig = sc.make_rig(rng, root="HeadProxy")
    worst = 0.0
    for trial in range(6):
        mesh = sc.make_mesh(rng, rig, N, weights="blendk_random", bones=8)  # Head + 7 hair bones
        extra = {h: sm.random_rotation(rng) for h in sc.HAIR}
        scale = {h: rng.uniform(0.3, 2.0, 3) * rng.choice([-1, 1], 3) for h in sc.HAIR}
        scale["Avatar"] = rng.uniform(0.5, 2.0, 3)
        world, rot = rig.hierarchy.evaluate(pose=pose_with(rng, extra), scale=scale)
        d_lo, d_hi = sc.random_deltas(rng, rig, N, 0.02), sc.random_deltas(rng, rig, N, 0.02)
        sv = rng.uniform(0, 1, N)
        for label, kw in (("same", {}), ("same-normalized", {"p2": "same-normalized"}),
                          ("tangent_float16", {"tangent_dtype": np.float16}),
                          ("keeps_tangent_morph", {"zero_tangent_morph": False})):
            m = mesh
            if label == "keeps_tangent_morph":
                m = sc.make_mesh(rng, rig, N, weights="blendk_random", bones=8, expr_tangent=0.2)
            e = sm.s3_error(rig, m, world, rot, d_lo, d_hi, sv, **kw)
            out.row("s3_transport", trial=trial, condition=label, **sm.stats(e))
            if label == "same":
                worst = max(worst, float(e.max()))
    out.verdict("H-A3-1", "PASS" if worst <= EXACT else "FAIL",
                f"S3 on 8-bone random LBS (random rotations, non-uniform and negative bone scales): max {worst:.3e} m",
                max_error_m=worst)
    rows = out.tables["s3_transport"]
    norm_min = min(r["max"] for r in rows if r["condition"] == "same-normalized")
    morph_min = min(r["max"] for r in rows if r["condition"] == "keeps_tangent_morph")
    out.verdict("H-A3-2", "PASS" if norm_min > NEG and morph_min > NEG else "FAIL",
                f"S3 failure modes: normalised tangent min-of-max {norm_min:.3e} m; tangent morph kept min-of-max "
                f"{morph_min:.3e} m", normalized_min_m=norm_min, tangent_morph_min_m=morph_min)
    # cost model: interval variants = keys + 1
    for verts in (10_000, 70_000, 130_000, 200_000):
        for keys in (3, 5, 9, 16):
            tris = 2 * verts
            out.row("s3_cost_model", vertices=verts, keys=keys, variants=keys + 1, skinned_vertices=verts * (keys + 1),
                    triangles=tris * (keys + 1), vertex_buffer_mib_at_56B=verts * (keys + 1) * 56 / 2 ** 20)


# ------------------------------------------------------------------------------------------------ suite 6: D1


def _g_two_bone(theta, w):
    c = np.exp(theta[0])
    r1 = sm.rotvec_to_matrix(theta[1:4])
    rr = sm.rotvec_to_matrix(theta[4:7])
    return c * r1 @ ((1 - w) * np.eye(3) + w * rr)


def _jac(fun, theta, eps=1e-7):
    f0 = fun(theta)
    j = np.zeros((f0.size, theta.size))
    for i in range(theta.size):
        tp = theta.copy()
        tp[i] += eps
        tm = theta.copy()
        tm[i] -= eps
        j[:, i] = (fun(tp) - fun(tm)) / (2 * eps)
    return j


def suite_d1(out: Out, rng):
    # local dimension of the set of G b consistent with (G n, G t) for several model classes
    n = np.array([0.0, 0.0, 1.0])
    t = np.array([1.0, 0.0, 0.0])
    b = np.cross(n, t)
    classes = {}

    def add(name, gfun, k):
        dims = []
        for _ in range(20):
            theta = rng.normal(size=k) * 0.6
            obs = lambda th: np.concatenate([gfun(th) @ n, gfun(th) @ t])
            gb = lambda th: gfun(th) @ b
            jo = _jac(obs, theta)
            jb = _jac(gb, theta)
            u, s, vt = np.linalg.svd(jo)
            rank = int(np.sum(s > 1e-6 * s[0]))
            null = vt[rank:].T
            dim = int(np.linalg.matrix_rank(jb @ null, tol=1e-6)) if null.size else 0
            dims.append(dim)
        classes[name] = dims
        out.row("d1_observability", model=name, parameters=k, observations=6,
                unobservable_gb_dim_min=min(dims), unobservable_gb_dim_max=max(dims))

    add("general 3x3 linear", lambda th: th.reshape(3, 3) + np.eye(3), 9)
    add("similarity c*R", lambda th: np.exp(th[0]) * sm.rotvec_to_matrix(th[1:4]), 4)
    add("2-bone LBS, known w=0.3", lambda th: _g_two_bone(th, 0.3), 7)
    add("2-bone LBS, unknown w", lambda th: _g_two_bone(th[:7], 1 / (1 + np.exp(-th[7]))), 8)
    q = sm.random_rotation(rng)
    add("2-bone LBS anchored (one bone rigid to root), known w=0.3",
        lambda th: np.exp(th[0]) * (0.7 * q + 0.3 * sm.rotvec_to_matrix(th[1:4])), 4)
    add("3-bone LBS, known w=(0.4,0.3,0.3)",
        lambda th: np.exp(th[0]) * (0.4 * sm.rotvec_to_matrix(th[1:4]) + 0.3 * sm.rotvec_to_matrix(th[4:7])
                                    + 0.3 * sm.rotvec_to_matrix(th[7:10])), 10)
    add("3-bone LBS anchored, known w=(0.4,0.3,0.3)",
        lambda th: np.exp(th[0]) * (0.4 * q + 0.3 * sm.rotvec_to_matrix(th[1:4]) + 0.3 * sm.rotvec_to_matrix(th[4:7])), 7)

    # trace the 1-D ambiguity family of the 2-bone known-w model and compare with the S2 error
    for w in (0.25, 0.5):
        for phi in (10, 30, 60):
            for chi_deg in (0, 45, 90):
                # b = n x t = (0,1,0); the relative rotation axis is at angle chi to b
                axis = np.array([np.sin(np.deg2rad(chi_deg)), np.cos(np.deg2rad(chi_deg)), 0.0])
                theta0 = np.concatenate([[0.0], rng.normal(size=3) * 0.5, axis * np.deg2rad(phi)])
                g0 = _g_two_bone(theta0, w)
                obs0 = np.concatenate([g0 @ n, g0 @ t])
                gb0 = g0 @ b
                gs = np.stack([g0 @ t, g0 @ n, np.cross(g0 @ n, g0 @ t) / np.sqrt(np.linalg.norm(np.cross(g0 @ n, g0 @ t)))], axis=1)
                s2_err = float(np.linalg.norm(gs[:, 2] - gb0))
                reach = []
                for direction in (+1, -1):
                    th = theta0.copy()
                    last_good = th.copy()
                    target = np.linalg.norm(th[4:7])
                    for _ in range(90):
                        target = target + direction * np.deg2rad(1.0)
                        if target <= 1e-6 or target > np.pi:
                            break
                        ok = False
                        for _it in range(40):
                            fun = lambda x: np.concatenate([np.concatenate([_g_two_bone(x, w) @ n, _g_two_bone(x, w) @ t]) - obs0,
                                                            [np.linalg.norm(x[4:7]) - target]])
                            r = fun(th)
                            if not np.all(np.isfinite(r)):
                                break
                            if np.linalg.norm(r) < 1e-12:
                                ok = True
                                break
                            jj = _jac(fun, th)
                            if not np.all(np.isfinite(jj)):
                                break
                            try:
                                step = np.linalg.lstsq(jj, -r, rcond=None)[0]
                            except np.linalg.LinAlgError:
                                break
                            nrm = np.linalg.norm(step)
                            th = th + (step if nrm < 0.5 else step * (0.5 / nrm))
                        if not ok:
                            th = last_good.copy()
                            break
                        last_good = th.copy()
                        reach.append((np.degrees(target), float(np.linalg.norm(_g_two_bone(th, w) @ b - gb0))))
                within = [e for a, e in reach if a <= 90.0]
                out.row("d1_ambiguity_two_bone", weight=w, phi_deg=phi, chi_deg=chi_deg, s2_error_per_unit=s2_err,
                        family_points=len(reach), max_deviation_within_90deg=max(within) if within else float("nan"),
                        min_phi_reached=min((a for a, _ in reach), default=float("nan")),
                        max_phi_reached=max((a for a, _ in reach), default=float("nan")))
    return classes


# ------------------------------------------------------------------------------------------------ suite 7: distributions


def suite_distribution(out: Out, rng):
    rig = sc.make_rig(rng, root="HeadProxy")
    mesh, bk, d, fr, ctx, *_ = two_bone_case(rng, rig, 0.5, 30, "random", 1.0)
    bins = np.linspace(0, 0.003, 61)
    series = []
    for m in ("s1", "tbn_scaled", "s2", "s2_anchored"):
        e = sm.evaluate(ctx, m)
        counts, _ = np.histogram(np.clip(e, 0, bins[-1] - 1e-12), bins=bins)
        for i, cnt in enumerate(counts):
            out.row("distribution_w05_phi30", method=m, bin_lo_m=float(bins[i]), bin_hi_m=float(bins[i + 1]), count=int(cnt))
        series.append((m, counts.tolist()))
    return bins, series


# ------------------------------------------------------------------------------------------------ main


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--output", type=Path, required=True)
    p.add_argument("--seed", type=int, default=SEED)
    a = p.parse_args()
    if a.output.exists():
        raise SystemExit(f"refusing to overwrite existing results: {a.output}")
    a.output.mkdir(parents=True)
    out = Out(a.output)
    rng = np.random.default_rng(a.seed)
    t0 = time.time()
    suite_s1(out, rng)
    suite_two_bone(out, rng)
    so = suite_second_order(out, rng)
    suite_k_bones(out, rng)
    suite_delta_magnitude(out, rng)
    suite_edges(out, rng)
    sigma_rows = suite_p2(out, rng)
    suite_s3(out, rng)
    classes = suite_d1(out, rng)
    bins, dist = suite_distribution(out, rng)
    out.write()
    figures(a.output, out, so, bins, dist)
    env = {"seed": a.seed, "vertices": N, "python": platform.python_version(), "numpy": np.__version__,
           "platform": platform.platform(), "elapsed_s": round(time.time() - t0, 1),
           "sources_sha256": {f.name: hashlib.sha256(f.read_bytes()).hexdigest()
                              for f in sorted(HERE.glob("*.py")) if f.name != "test_skinning_math.py"}}
    (a.output / "summary.json").write_text(json.dumps({"environment": env, "verdicts": out.verdicts,
                                                       "d1_classes": classes}, indent=2) + "\n")
    write_summary_md(a.output, out, env)
    sums = []
    for f in sorted(a.output.iterdir()):
        if f.name != "SHA256SUMS":
            sums.append(f"{hashlib.sha256(f.read_bytes()).hexdigest()}  results/{a.output.name}/{f.name}")
    (a.output / "SHA256SUMS").write_text("\n".join(sums) + "\n")
    print(f"done in {env['elapsed_s']} s -> {a.output}")
    return 0 if all(v["status"] not in ("FAIL",) for v in out.verdicts) else 1


def figures(root: Path, out: Out, so, bins, dist):
    floor = 1e-6  # mm; float64-exact results (~1e-12 mm) are drawn at this floor
    rows = [r for r in out.tables["two_bone_sweep"] if r["weight"] == 0.5 and r["axis"] == "random" and r["avatar_scale"] == 1.0]
    order = [("naive", "naive (+D)"), ("s1", "S1 Head-frame (|n'|)"), ("tbn_scaled", "TBN orthonormal + scale"),
             ("s2", "S2 Skinned-frame"), ("s2_anchored", "S2-A anchored (exploratory)"), ("s3", "S3 transport")]
    series = []
    for m, label in order:
        pts = sorted((r["phi_deg"], r["max"] * 1000) for r in rows if r["method"] == m and r["phi_deg"] > 0)
        series.append((label, [(x, max(y, floor)) for x, y in pts]))
    hf = sorted((r["phi_deg"], r["analytic_bound_m"] * 1000) for r in rows if r["method"] == "s1" and r["phi_deg"] > 0)
    s2b = sorted((r["phi_deg"], r["analytic_bound_m"] * 1000) for r in rows if r["method"] == "s2" and r["phi_deg"] > 0)
    series += [("bound: c w 2sin(phi/2)|D|", hf), ("bound: S2 analytic", s2b)]
    svgplot.line_chart(root / "fig_two_bone_max_error.svg", series, title="2-bone blend (w = 0.5), |D| = 10 mm, scale 1",
                       xlabel="relative rotation phi (deg)", ylabel="max position error (mm, log)", logy=True,
                       dashed=("bound: c w 2sin(phi/2)|D|", "bound: S2 analytic"),
                       note="S2-A and S3 are exact in float64 (~1e-12 mm) and drawn at 1e-6 mm. Data: two_bone_sweep.csv")
    ratio = []
    for w in (0.25, 0.5, 0.75):
        pts = []
        for phi in (5, 10, 20, 30, 45, 60, 90):
            sel = [r for r in out.tables["two_bone_sweep"] if r["weight"] == w and r["phi_deg"] == phi]
            s2v = [r["max"] for r in sel if r["method"] == "s2"]
            tbv = [r["max"] for r in sel if r["method"] == "tbn_scaled"]
            pts.append((phi, float(np.median([a / b for a, b in zip(s2v, tbv)]))))
        ratio.append((f"w = {w}", pts))
    svgplot.line_chart(root / "fig_s2_over_tbn.svg", ratio, title="S2 max error / TBN-scaled max error (median over axes, scales)",
                       xlabel="relative rotation phi (deg)", ylabel="ratio (< 1: S2 better)",
                       note="Data: two_bone_sweep.csv")
    labels = {"s2": "S2 Skinned-frame", "tbn_scaled": "TBN orthonormal + scale", "similarity": "closest similarity",
              "s1": "S1 Head-frame"}
    svgplot.line_chart(root / "fig_second_order.svg", [(labels[m], [(x, y * 1000) for x, y in pts]) for m, pts in so.items()],
                       title="Order of the error in phi (w = 0.5, |D| = 10 mm)", xlabel="phi (deg, log)",
                       ylabel="max position error (mm, log)", logx=True, logy=True, note="Data: second_order.csv")
    svgplot.histogram(root / "fig_distribution_w05_phi30.svg",
                      [({"s1": "S1 Head-frame", "tbn_scaled": "TBN orthonormal + scale", "s2": "S2 Skinned-frame",
                         "s2_anchored": "S2-A anchored"}[m], c) for m, c in dist],
                      title="Per-vertex error distribution, w = 0.5, phi = 30 deg", xlabel="position error (mm)",
                      bins=[b * 1000 for b in bins], note="4,096 vertices; last bin collects errors >= 3 mm. Data: distribution_w05_phi30.csv")


def write_summary_md(root: Path, out: Out, env):
    lines = ["# E0 results (generated)", "", f"- seed {env['seed']}, {env['vertices']} vertices, Python {env['python']}, "
             f"NumPy {env['numpy']}, {env['platform']}, {env['elapsed_s']} s", "",
             "| ID | status | detail |", "|---|---|---|"]
    for v in out.verdicts:
        lines.append(f"| {v['id']} | {v['status']} | {v['detail']} |")
    lines += ["", "Interpretation and derivations: docs/experiments/SKINNING_METHOD_COMPARISON.md."]
    (root / "summary.md").write_text("\n".join(lines) + "\n")


if __name__ == "__main__":
    raise SystemExit(main())
