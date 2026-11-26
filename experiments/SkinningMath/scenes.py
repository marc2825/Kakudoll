"""Synthetic rigs and meshes for E0. Every quantity is generated from a recorded seed."""
from __future__ import annotations

import numpy as np

from skinning_math import Hierarchy, Mesh, Node, Rig, random_rotation, rodrigues

HAIR = [f"Hair{i}" for i in range(1, 8)]
RIGID = ["Head", "HeadAccA", "HeadAccB"]


def make_rig(rng: np.random.Generator, *, arm_scale: float = 1.0, rho: float = 1.0, root: str = "HeadProxy",
             misaligned: bool = True, renderer_parent: str = "Avatar") -> Rig:
    """Humanoid-like hierarchy with arbitrary rest rotations.

    arm_scale: uniform scale of the Armature node (FBX exports often use 100 with bone offsets in 1/100 units).
    rho:       uniform scale of the Renderer node at bind (the mesh data is stored in 1/rho units).
    root:      SkinnedMeshRenderer.rootBone ("Head", "HeadProxy" = canonical child of Head, or "Hips").
    """
    def rnd_rot(max_deg=180.0):
        if not misaligned:
            return np.eye(3)
        return rodrigues(rng.normal(size=3), rng.uniform(0, max_deg)) if max_deg < 180 else random_rotation(rng)

    u = 1.0 / arm_scale
    nodes = [
        Node("Avatar", -1, rng.uniform(-2, 2, 3), rodrigues([0, 1, 0], rng.uniform(-180, 180)), np.ones(3)),
        Node("Armature", 0, np.zeros(3), rnd_rot(), np.full(3, arm_scale)),
        Node("Hips", 1, rng.uniform(-1, 1, 3) * u, rnd_rot(), np.ones(3)),
        Node("Spine", 2, rng.uniform(-0.2, 0.2, 3) * u, rnd_rot(), np.ones(3)),
        Node("Neck", 3, rng.uniform(-0.3, 0.3, 3) * u, rnd_rot(), np.ones(3)),
        Node("Head", 4, rng.uniform(-0.1, 0.1, 3) * u, rnd_rot(), np.ones(3)),
        Node("HeadAccA", 5, rng.uniform(-0.1, 0.1, 3) * u, rnd_rot(), np.ones(3)),
        Node("HeadAccB", 5, rng.uniform(-0.1, 0.1, 3) * u, rnd_rot(), np.ones(3)),
    ]
    # Canonical child proxy: chosen so that its WORLD rotation at bind is an arbitrary canonical frame F0.
    hierarchy = Hierarchy(nodes)
    world, rot = hierarchy.evaluate()
    f0 = rodrigues([0, 1, 0], rng.uniform(-180, 180))
    head_rot = rot[hierarchy.index("Head")]
    nodes.append(Node("HeadProxy", 5, rng.uniform(-0.05, 0.05, 3) * u, head_rot.T @ f0, np.ones(3)))
    for name in HAIR:
        nodes.append(Node(name, 5, rng.uniform(-0.1, 0.1, 3) * u, rnd_rot(), np.ones(3)))
    nodes.append(Node("Renderer", [n.name for n in nodes].index(renderer_parent),
                      rng.uniform(-1, 1, 3), rnd_rot(), np.full(3, rho)))
    bones = ["Head", "HeadAccA", "HeadAccB", "Neck", "Spine"] + HAIR
    return Rig(Hierarchy(nodes), bones, "Renderer", root, list(RIGID))


def head_center(rig: Rig) -> np.ndarray:
    world, _ = rig.hierarchy.evaluate()
    return world[rig.hierarchy.index("Head")][:3, 3]


def make_mesh(rng: np.random.Generator, rig: Rig, count: int = 4096, *, weights: str = "rigid",
              w: float = 0.5, bones: int = 2, normal_len=(1.0, 1.0), tangent_len=(1.0, 1.0),
              nt_angle_deg: float | None = None, expr_pos_m: float = 0.003, expr_normal: float = 0.0,
              expr_tangent: float = 0.0, expr_frame_rot_deg: float = 0.0) -> Mesh:
    """Points on a head-sized ellipsoid around the bind head position, converted into mesh-local coordinates."""
    world, _ = rig.hierarchy.evaluate()
    r0 = world[rig.hierarchy.index(rig.renderer)]
    lin = r0[:3, :3]
    rho = np.cbrt(np.linalg.det(lin))
    q_r = lin / rho
    u = rng.normal(size=(count, 3))
    u /= np.linalg.norm(u, axis=1, keepdims=True)
    radii = np.array([0.08, 0.11, 0.095])
    p_world = head_center(rig) + u * radii
    n_world = u / radii ** 2
    n_world /= np.linalg.norm(n_world, axis=1, keepdims=True)
    tmp = rng.normal(size=(count, 3))
    t_world = tmp - np.sum(tmp * n_world, axis=1, keepdims=True) * n_world
    t_world /= np.linalg.norm(t_world, axis=1, keepdims=True)
    if nt_angle_deg is not None:  # basis degeneracy test: the angle between n and t is exactly nt_angle_deg
        a = np.deg2rad(nt_angle_deg)
        t_world = np.sin(a) * _perp(n_world, rng) + np.cos(a) * n_world
    inv = np.linalg.inv(r0)
    p = (inv @ np.c_[p_world, np.ones(count)].T).T[:, :3]
    n = n_world @ q_r          # = q_r^T n_world per row
    t = t_world @ q_r
    n *= rng.uniform(*normal_len, size=(count, 1))
    t *= rng.uniform(*tangent_len, size=(count, 1))
    tw = rng.choice([-1.0, 1.0], size=count)
    wmat = np.zeros((count, len(rig.bone_names)))
    col = {b: i for i, b in enumerate(rig.bone_names)}
    if weights == "rigid":
        wmat[:, [col[b] for b in rig.rigid_bones]] = rng.dirichlet(np.ones(3), size=count)
    elif weights == "head":
        wmat[:, col["Head"]] = 1.0
    elif weights == "blend2":
        ww = np.full(count, w) if w is not None else rng.uniform(0, 1, count)
        wmat[:, col["Head"]] = 1.0 - ww
        wmat[:, col["Hair1"]] = ww
    elif weights == "single_hair":
        wmat[:, col["Hair1"]] = 1.0
    elif weights in ("blendk_equal", "blendk_random"):
        cols = [col["Head"]] + [col[h] for h in HAIR[: bones - 1]]
        if weights == "blendk_equal":
            wmat[:, cols] = 1.0 / bones
        else:
            wmat[:, cols] = rng.dirichlet(np.ones(bones), size=count)
    elif weights == "hair_chain_random":  # no head weight at all: two or more moving bones
        cols = [col[h] for h in HAIR[:bones]]
        wmat[:, cols] = rng.dirichlet(np.ones(bones), size=count)
    else:
        raise ValueError(weights)
    e = _to_local_vec(rng.normal(size=(count, 3)), lin)
    e *= expr_pos_m / np.linalg.norm(e @ lin.T, axis=1, keepdims=True) if expr_pos_m > 0 else 0.0
    en = _random_vectors(rng, count, expr_normal)
    et = _random_vectors(rng, count, expr_tangent)
    if expr_frame_rot_deg > 0:  # unit-preserving shape normals/tangents: the target frame is the base frame rotated
        axes = rng.normal(size=(count, 3))
        rots = np.stack([rodrigues(a, expr_frame_rot_deg) for a in axes])
        en = np.einsum("nij,nj->ni", rots, n) - n
        et = np.einsum("nij,nj->ni", rots, t) - t
    return Mesh(p=p, n=n, t=t, tw=tw, weights=wmat, e=e, en=en, et=et)


def _perp(n, rng):
    tmp = rng.normal(size=n.shape)
    v = tmp - np.sum(tmp * n, axis=1, keepdims=True) * n
    return v / np.linalg.norm(v, axis=1, keepdims=True)


def _random_vectors(rng, count, magnitude):
    v = rng.normal(size=(count, 3))
    v /= np.linalg.norm(v, axis=1, keepdims=True)
    return v * magnitude


def _to_local_vec(v_world, lin):
    return np.linalg.solve(lin, v_world.T).T


def random_deltas(rng: np.random.Generator, rig: Rig, count: int, magnitude_m: float) -> np.ndarray:
    """Mesh-local deltas whose WORLD length at bind equals magnitude_m."""
    world, _ = rig.hierarchy.evaluate()
    lin = world[rig.hierarchy.index(rig.renderer)][:3, :3]
    v = rng.normal(size=(count, 3))
    v /= np.linalg.norm(v, axis=1, keepdims=True)
    return _to_local_vec(v * magnitude_m, lin)


def body_pose(rng: np.random.Generator, max_deg: float = 60.0) -> dict[str, np.ndarray]:
    """Random rotations of the avatar and the spine chain above (and including) the head."""
    pose = {}
    for name in ("Avatar", "Hips", "Spine", "Neck", "Head"):
        pose[name] = rodrigues(rng.normal(size=3), rng.uniform(0, max_deg))
    return pose


AXES = {"x": np.array([1.0, 0, 0]), "y": np.array([0, 1.0, 0]), "z": np.array([0, 0, 1.0])}


def hair_axis(rng, mode: str) -> np.ndarray:
    if mode == "random":
        v = rng.normal(size=3)
        return v / np.linalg.norm(v)
    return AXES[mode]
