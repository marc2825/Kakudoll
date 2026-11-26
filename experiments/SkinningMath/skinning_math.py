"""E0: independent NumPy reference for composing view-dependent vertex deltas with Linear Blend Skinning.

This module is written from the definitions in docs/experiments/SKINNING_METHOD_COMPARISON.md and the Unity
conventions recorded in docs/experiments/VRC_P0_S1_HEAD_FRAME.md. It does not import or copy the reference
scripts of the external report. Column vectors and 4x4 homogeneous matrices are used throughout.

Conventions (Unity):
  * Transform.localToWorldMatrix = parent.localToWorldMatrix @ TRS(localPosition, localRotation, localScale)
  * Transform.rotation           = parent.rotation @ localRotation            (scale is ignored)
  * bindpose_i                   = bone_i.worldToLocal(bind) @ renderer.localToWorld(bind)
  * skin matrix S_j(t)           = sum_i w_ji bone_i.localToWorld(t) @ bindpose_i
  * model matrix hypothesis H1   = TRS(rootBone.position, rootBone.rotation, 1)   (measured in S1 for 2022.3.22f1)
  * model matrix hypothesis H2   = rootBone.localToWorldMatrix                    (alternative, tested on purpose)
"""
from __future__ import annotations

from dataclasses import dataclass, field
from typing import Callable

import numpy as np

# --------------------------------------------------------------------------------------------- transforms


def rodrigues(axis, degrees: float) -> np.ndarray:
    """Rotation matrix about `axis` (any non-zero 3-vector) by `degrees`."""
    a = np.asarray(axis, dtype=float)
    a = a / np.linalg.norm(a)
    theta = np.deg2rad(degrees)
    k = np.array([[0.0, -a[2], a[1]], [a[2], 0.0, -a[0]], [-a[1], a[0], 0.0]])
    return np.eye(3) + np.sin(theta) * k + (1.0 - np.cos(theta)) * (k @ k)


def rotvec_to_matrix(v) -> np.ndarray:
    v = np.asarray(v, dtype=float)
    angle = np.linalg.norm(v)
    if angle < 1e-15:
        return np.eye(3)
    return rodrigues(v / angle, np.rad2deg(angle))


def random_rotation(rng: np.random.Generator) -> np.ndarray:
    """Uniformly distributed rotation (unit quaternion from a 4D Gaussian)."""
    q = rng.normal(size=4)
    q /= np.linalg.norm(q)
    w, x, y, z = q
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)],
    ])


def trs(t, r, s) -> np.ndarray:
    """4x4 TRS. `s` is a scalar or a 3-vector (applied in the local frame before the rotation)."""
    m = np.eye(4)
    s = np.broadcast_to(np.asarray(s, dtype=float), (3,))
    m[:3, :3] = np.asarray(r, dtype=float) @ np.diag(s)
    m[:3, 3] = np.asarray(t, dtype=float)
    return m


def angle_between_rotations(a: np.ndarray, b: np.ndarray) -> float:
    c = (np.trace(a.T @ b) - 1.0) / 2.0
    return float(np.degrees(np.arccos(np.clip(c, -1.0, 1.0))))


def polar_rotation(m: np.ndarray) -> np.ndarray:
    """Closest proper rotation to `m` (Frobenius), via SVD."""
    u, _, vt = np.linalg.svd(m)
    d = np.sign(np.linalg.det(u @ vt))
    return u @ np.diag([1.0, 1.0, d]) @ vt


# --------------------------------------------------------------------------------------------- hierarchy


@dataclass
class Node:
    name: str
    parent: int
    t: np.ndarray
    r: np.ndarray
    s: np.ndarray


@dataclass
class Hierarchy:
    nodes: list[Node]

    def index(self, name: str) -> int:
        for i, n in enumerate(self.nodes):
            if n.name == name:
                return i
        raise KeyError(name)

    def evaluate(self, pose: dict[str, np.ndarray] | None = None,
                 scale: dict[str, np.ndarray] | None = None,
                 translate: dict[str, np.ndarray] | None = None):
        """World matrices and Unity world rotations. `pose` post-multiplies the local rotation."""
        pose = pose or {}
        scale = scale or {}
        translate = translate or {}
        world = [None] * len(self.nodes)
        rot = [None] * len(self.nodes)
        for i, n in enumerate(self.nodes):
            r_local = n.r @ pose.get(n.name, np.eye(3))
            s_local = scale.get(n.name, n.s)
            t_local = n.t + translate.get(n.name, np.zeros(3))
            local = trs(t_local, r_local, s_local)
            if n.parent < 0:
                world[i] = local
                rot[i] = r_local
            else:
                world[i] = world[n.parent] @ local
                rot[i] = rot[n.parent] @ r_local
        return np.stack(world), np.stack(rot)


# --------------------------------------------------------------------------------------------- rig + mesh


@dataclass
class Rig:
    hierarchy: Hierarchy
    bone_names: list[str]          # skinning bones (SkinnedMeshRenderer.bones)
    renderer: str                  # node that holds the SkinnedMeshRenderer
    root_bone: str                 # SkinnedMeshRenderer.rootBone
    rigid_bones: list[str]         # bones static relative to the head (S1 rigid set)
    head_bone: str = "Head"

    def bind(self):
        world, rot = self.hierarchy.evaluate()
        r0 = world[self.hierarchy.index(self.renderer)]
        bones = np.stack([world[self.hierarchy.index(b)] for b in self.bone_names])
        bindposes = np.linalg.inv(bones) @ r0
        return r0, bindposes


@dataclass
class Mesh:
    p: np.ndarray              # (N,3) mesh-local bind positions
    n: np.ndarray              # (N,3) normals (may be non-unit on purpose)
    t: np.ndarray              # (N,3) tangent xyz
    tw: np.ndarray             # (N,)  tangent.w (+1/-1)
    weights: np.ndarray        # (N,B) dense, rows sum to 1
    e: np.ndarray | None = None    # expression position delta (mesh-local)
    en: np.ndarray | None = None   # expression normal delta
    et: np.ndarray | None = None   # expression tangent delta

    @property
    def count(self) -> int:
        return self.p.shape[0]


def model_matrix(world: np.ndarray, rot: np.ndarray, rig: Rig, hypothesis: str) -> np.ndarray:
    i = rig.hierarchy.index(rig.root_bone)
    if hypothesis == "H1":
        return trs(world[i][:3, 3], rot[i], 1.0)
    if hypothesis == "H2":
        return world[i].copy()
    raise ValueError(hypothesis)


def transform_direction(g: np.ndarray, v: np.ndarray, p2: str) -> np.ndarray:
    """Per-vertex direction transform for the P2 hypotheses. g: (N,3,3), v: (N,3)."""
    if p2 in ("same", "same-normalized"):
        out = np.einsum("nij,nj->ni", g, v)
    elif p2 in ("invT", "invT-normalized"):
        out = np.einsum("nji,nj->ni", np.linalg.inv(g), v)
    else:
        raise ValueError(p2)
    if p2.endswith("normalized"):
        out = out / np.linalg.norm(out, axis=1, keepdims=True)
    return out


@dataclass
class Frame:
    """Everything the vertex shader receives for one pose, plus the exact quantities for analysis."""
    y: np.ndarray        # skinned object-space position (with expression)
    n: np.ndarray        # skinned normal under the chosen P2 hypothesis
    t: np.ndarray        # skinned tangent xyz under the chosen P2 hypothesis
    tw: np.ndarray
    g: np.ndarray        # exact G_j = L_M^-1 A_j  (N,3,3)
    m: np.ndarray        # model matrix 4x4
    s: np.ndarray        # blended world skin matrix (N,4,4)
    p_in: np.ndarray     # p + e (pre-skin position fed to skinning)


def skin(rig: Rig, mesh: Mesh, world: np.ndarray, rot: np.ndarray, *, hypothesis: str = "H1",
         p2: str = "same", expression: float = 1.0) -> Frame:
    _, bindposes = rig.bind()
    bones = np.stack([world[rig.hierarchy.index(b)] for b in rig.bone_names])
    skins = bones @ bindposes                                         # (B,4,4)
    s = np.einsum("nb,bij->nij", mesh.weights, skins)                 # (N,4,4)
    m = model_matrix(world, rot, rig, hypothesis)
    minv = np.linalg.inv(m)
    e = mesh.e if mesh.e is not None else np.zeros_like(mesh.p)
    en = mesh.en if mesh.en is not None else np.zeros_like(mesh.p)
    et = mesh.et if mesh.et is not None else np.zeros_like(mesh.p)
    p_in = mesh.p + expression * e
    yh = np.einsum("ij,njk,nk->ni", minv, s, np.c_[p_in, np.ones(mesh.count)])
    g = np.einsum("ij,njk->nik", minv[:3, :3], s[:, :3, :3])
    n_out = transform_direction(g, mesh.n + expression * en, p2)
    t_out = transform_direction(g, mesh.t + expression * et, p2)
    return Frame(yh[:, :3], n_out, t_out, mesh.tw.copy(), g, m, s, p_in)


def world_of(frame: Frame, offset_object: np.ndarray) -> np.ndarray:
    """World position of `frame.y + offset_object` through the model matrix."""
    q = frame.y + offset_object
    return (frame.m @ np.c_[q, np.ones(q.shape[0])].T).T[:, :3]


def ground_truth(frame: Frame, d: np.ndarray) -> np.ndarray:
    """x_pre = S_j (p + e + D): the delta applied BEFORE skinning (definition, float64)."""
    q = frame.p_in + d
    return np.einsum("nij,nj->ni", frame.s, np.c_[q, np.ones(q.shape[0])])[:, :3]


# --------------------------------------------------------------------------------------------- bake


@dataclass
class Bake:
    """Build-time data. Computed once from the bind pose; never from a runtime pose."""
    q: np.ndarray            # 3x3 orthonormal part of G for the rigid head set at bind
    k_full: np.ndarray       # 3x3 G at bind for the head bone (includes the bind-time object scale c_bind)
    c_bind: float            # |det k_full|^(1/3)
    n_len: np.ndarray        # (N,) |n_bind|
    rigid_weight: np.ndarray  # (N,) r_j = sum of weights on rigid bones
    g_rest: np.ndarray       # (N,3,3) per-vertex G at the bind pose (post-skin corrective baked at rest)
    rest_n: np.ndarray       # skinned bind normal / tangent at the bind pose (P2 = same)
    rest_t: np.ndarray
    head_col: int


def bake(rig: Rig, mesh: Mesh, hypothesis: str = "H1") -> Bake:
    world, rot = rig.hierarchy.evaluate()
    rest = skin(rig, mesh, world, rot, hypothesis=hypothesis, p2="same", expression=0.0)
    _, bindposes = rig.bind()
    h = rig.bone_names.index(rig.head_bone)
    m = model_matrix(world, rot, rig, hypothesis)
    k_full = np.linalg.inv(m)[:3, :3] @ (world[rig.hierarchy.index(rig.head_bone)] @ bindposes[h])[:3, :3]
    det = np.linalg.det(k_full)
    if abs(det) < 1e-300:
        raise ValueError("bind-time head transform is singular")
    c_bind = abs(det) ** (1.0 / 3.0)
    q = k_full / c_bind  # orthonormal; improper (det -1) if the bind itself is mirrored
    rigid_cols = [rig.bone_names.index(b) for b in rig.rigid_bones]
    return Bake(q=q, k_full=k_full, c_bind=float(c_bind), n_len=np.linalg.norm(mesh.n, axis=1),
                rigid_weight=mesh.weights[:, rigid_cols].sum(axis=1), g_rest=rest.g,
                rest_n=rest.n, rest_t=rest.t, head_col=h)


# --------------------------------------------------------------------------------------------- methods


def _norm(v):
    return np.linalg.norm(v, axis=1)


def _bmat(cols):
    return np.stack(cols, axis=2)  # (N,3,3) with given column vectors


def _orthonormal_frame(n, t, tw=None):
    nh = n / _norm(n)[:, None]
    tt = t - np.sum(t * nh, axis=1)[:, None] * nh
    th = tt / _norm(tt)[:, None]
    b = np.cross(nh, th)
    if tw is not None:
        b = b * tw[:, None]
    return _bmat([th, nh, b])


def m_naive(ctx):
    return ctx.d


def m_s1(ctx):
    """S1: delta = |n'| * (Q D / |n_bind|). Exact for head-rigid vertices if P2 = same."""
    baked = ctx.d @ ctx.bake.q.T / ctx.bake.n_len[:, None]
    return _norm(ctx.frame.n)[:, None] * baked


def m_s1_oracle(ctx):
    """S1 with the exact (unobservable) object scale c(t) of the head. Analysis only."""
    return ctx.c_true * (ctx.d @ ctx.bake.q.T)


def m_s1_raw_len(ctx):
    """S1 without dividing by |n_bind| (only exact when bind normals are unit length)."""
    return _norm(ctx.frame.n)[:, None] * (ctx.d @ ctx.bake.q.T)


def m_s1_masked(ctx):
    return ctx.bake.rigid_weight[:, None] * m_s1(ctx)


def m_s1_no_sigma(ctx):
    """Negative control: constant rest-time correction for the head (no runtime scale)."""
    return ctx.d @ ctx.bake.k_full.T


def m_s1_no_k(ctx):
    """Negative control: runtime scale but no axis correction."""
    return (_norm(ctx.frame.n) / ctx.bake.n_len)[:, None] * ctx.d


def m_fable_literal(ctx):
    """The external report's shader sketch taken literally: K includes the bind-time mesh scale and sigma = |n'|."""
    return _norm(ctx.frame.n)[:, None] * (ctx.d @ ctx.bake.k_full.T)


def m_post_rest(ctx):
    """Comparator 7: post-skinning corrective baked at the rest pose with the per-vertex rest G (constant)."""
    return np.einsum("nij,nj->ni", ctx.bake.g_rest, ctx.d)


def s2_coefficients(mesh_n, mesh_t, d):
    b = np.cross(mesh_n, mesh_t)
    basis = _bmat([mesh_t, mesh_n, b])
    return np.linalg.solve(basis, d[:, :, None])[:, :, 0], b


def m_s2(ctx):
    """S2 (external report): D = a t + g n + b (n x t); delta = a t' + g n' + b (n' x t') / sigma_hat."""
    coef, b = s2_coefficients(ctx.mesh.n, ctx.mesh.t, ctx.d)
    bs = np.cross(ctx.frame.n, ctx.frame.t)
    sig = np.sqrt(_norm(bs) / _norm(b))
    return coef[:, 0:1] * ctx.frame.t + coef[:, 1:2] * ctx.frame.n + coef[:, 2:3] * bs / sig[:, None]


def m_s2_tw(ctx):
    """S2 variant that uses tangent.w handedness at bake but NOT at runtime (mismatch control)."""
    b = np.cross(ctx.mesh.n, ctx.mesh.t) * ctx.mesh.tw[:, None]
    basis = _bmat([ctx.mesh.t, ctx.mesh.n, b])
    coef = np.linalg.solve(basis, ctx.d[:, :, None])[:, :, 0]
    bs = np.cross(ctx.frame.n, ctx.frame.t)
    sig = np.sqrt(_norm(bs) / _norm(b))
    return coef[:, 0:1] * ctx.frame.t + coef[:, 1:2] * ctx.frame.n + coef[:, 2:3] * bs / sig[:, None]


def _tbn(ctx, scaled: bool):
    """Comparator 6: generic tangent-space correction with orthonormalised frames (Gram-Schmidt).

    The delta is expressed in the orthonormal skinned frame of the REST pose (as a post-skinning tangent-space
    corrective is authored), and re-applied in the current orthonormal frame. `scaled` multiplies by the ratio of
    normal lengths (a scale-aware variant); without it the frame is purely orthonormal.
    """
    rest_obj = np.einsum("nij,nj->ni", ctx.bake.g_rest, ctx.d)
    f_rest = _orthonormal_frame(ctx.bake.rest_n, ctx.bake.rest_t)
    coef = np.einsum("nji,nj->ni", f_rest, rest_obj)
    f_now = _orthonormal_frame(ctx.frame.n, ctx.frame.t)
    out = np.einsum("nij,nj->ni", f_now, coef)
    if scaled:
        out *= (_norm(ctx.frame.n) / _norm(ctx.bake.rest_n))[:, None]
    return out


def m_tbn(ctx):
    return _tbn(ctx, scaled=False)


def m_tbn_scaled(ctx):
    return _tbn(ctx, scaled=True)


def s2_matrix(mesh_n, mesh_t, frame_n, frame_t):
    """The (linear) operator H with delta = H D used by S2."""
    b = np.cross(mesh_n, mesh_t)
    bs = np.cross(frame_n, frame_t)
    sig = np.sqrt(_norm(bs) / _norm(b))
    return _bmat([frame_t, frame_n, bs / sig[:, None]]) @ np.linalg.inv(_bmat([mesh_t, mesh_n, b]))


def m_similarity(ctx):
    """D1 alternative: replace S2's operator by its closest similarity (rotation x mean singular value)."""
    h = s2_matrix(ctx.mesh.n, ctx.mesh.t, ctx.frame.n, ctx.frame.t)
    u, sv, vt = np.linalg.svd(h)
    d = np.sign(np.linalg.det(u @ vt))
    fix = np.ones((h.shape[0], 3))
    fix[:, 2] = d
    r = (u * fix[:, None, :]) @ vt
    return sv.mean(axis=1)[:, None] * np.einsum("nij,nj->ni", r, ctx.d)


def _rotation_from_pairs(n, t, rn, rt):
    """Rotation (N,3,3) mapping the orthonormal frame of (n, t) onto that of (rn, rt)."""
    src = _orthonormal_frame(n, t)
    dst = _orthonormal_frame(rn, rt)
    return dst @ np.transpose(src, (0, 2, 1))


def anchored_gradient(n, t, n_obs, t_obs, w, q):
    """D1 exploratory 'S2-A': recover G = c((1-w) Q + w R) from G n and G t (vectorised).

    Q is the known (bake-time) orthonormal direction matrix of a bone rigid to the root, w the known weight of the
    second bone, R (rotation) and c (scale) unknown. With x = 1/c, |x n' - (1-w) Q n| = w |n| (and the same for t)
    gives a quadratic in x. Of the two positive roots the one whose R is closer to Q is taken (the other one is a
    180 degree flip at small angles). Returns G estimates (N,3,3) and a validity mask.
    """
    a = 1.0 - w
    qn = n @ q.T
    qt = t @ q.T
    c2 = np.sum(n_obs * n_obs, 1) + np.sum(t_obs * t_obs, 1)
    c1 = -2 * a * (np.sum(n_obs * qn, 1) + np.sum(t_obs * qt, 1))
    c0 = (a * a - w * w) * (np.sum(n * n, 1) + np.sum(t * t, 1))
    disc = np.maximum(c1 * c1 - 4 * c2 * c0, 0.0)
    sq = np.sqrt(disc)
    with np.errstate(divide="ignore", invalid="ignore"):
        roots = np.stack([(-c1 + sq) / (2 * c2), (-c1 - sq) / (2 * c2)], axis=1)
    best_g = np.full((n.shape[0], 3, 3), np.nan)
    best_angle = np.full(n.shape[0], np.inf)
    safe_w = np.where(w > 1e-12, w, 1.0)
    for k in range(2):
        x = roots[:, k]
        valid = np.isfinite(x) & (x > 0)
        rn = (x[:, None] * n_obs - a[:, None] * qn) / safe_w[:, None]
        rt = (x[:, None] * t_obs - a[:, None] * qt) / safe_w[:, None]
        with np.errstate(divide="ignore", invalid="ignore"):
            r = _rotation_from_pairs(n, t, rn, rt)
            g = (a[:, None, None] * q + w[:, None, None] * r) / x[:, None, None]
        tr = np.einsum("ij,nij->n", q, r)
        angle = np.degrees(np.arccos(np.clip((tr - 1) / 2, -1, 1)))
        valid &= np.all(np.isfinite(g), axis=(1, 2))
        take = valid & (angle < best_angle)
        best_g[take] = g[take]
        best_angle[take] = angle[take]
    rigid = w <= 1e-12
    best_g[rigid] = (_norm(n_obs[rigid]) / _norm(n[rigid]))[:, None, None] * q
    ok = np.all(np.isfinite(best_g), axis=(1, 2))
    return best_g, ok


def m_s2_anchored(ctx):
    h = ctx.bake.head_col
    w_other = 1.0 - ctx.mesh.weights[:, h]
    g, ok = anchored_gradient(ctx.mesh.n, ctx.mesh.t, ctx.frame.n, ctx.frame.t, w_other, ctx.bake.q)
    out = np.einsum("nij,nj->ni", g, ctx.d)
    out[~ok] = m_s2(ctx)[~ok]
    return out


METHODS: dict[str, Callable] = {
    "naive": m_naive,
    "s1": m_s1,
    "s1_oracle_scale": m_s1_oracle,
    "s1_raw_len": m_s1_raw_len,
    "s1_masked": m_s1_masked,
    "s1_no_sigma": m_s1_no_sigma,
    "s1_no_k": m_s1_no_k,
    "fable_literal": m_fable_literal,
    "post_rest": m_post_rest,
    "s2": m_s2,
    "s2_tw_mismatch": m_s2_tw,
    "tbn": m_tbn,
    "tbn_scaled": m_tbn_scaled,
    "similarity": m_similarity,
    "s2_anchored": m_s2_anchored,
}

# linear operators H_j (delta = H_j D) for the SVD worst case. Methods that are linear in D for fixed shader inputs.


def operator(name: str, ctx) -> np.ndarray:
    n = ctx.mesh.count
    eye = np.broadcast_to(np.eye(3), (n, 3, 3))
    if name == "naive":
        return eye.copy()
    if name == "s1":
        return (_norm(ctx.frame.n) / ctx.bake.n_len)[:, None, None] * ctx.bake.q
    if name == "s1_oracle_scale":
        return ctx.c_true[:, :, None] * ctx.bake.q
    if name == "s1_masked":
        return (ctx.bake.rigid_weight * _norm(ctx.frame.n) / ctx.bake.n_len)[:, None, None] * ctx.bake.q
    if name == "post_rest":
        return ctx.bake.g_rest
    if name == "s1_raw_len":
        return _norm(ctx.frame.n)[:, None, None] * ctx.bake.q
    if name == "s2_anchored":
        h = ctx.bake.head_col
        g, _ = anchored_gradient(ctx.mesh.n, ctx.mesh.t, ctx.frame.n, ctx.frame.t, 1.0 - ctx.mesh.weights[:, h],
                                 ctx.bake.q)
        return g
    if name == "s2":
        return s2_matrix(ctx.mesh.n, ctx.mesh.t, ctx.frame.n, ctx.frame.t)
    if name in ("tbn", "tbn_scaled"):
        f_rest = _orthonormal_frame(ctx.bake.rest_n, ctx.bake.rest_t)
        f_now = _orthonormal_frame(ctx.frame.n, ctx.frame.t)
        h = f_now @ np.transpose(f_rest, (0, 2, 1)) @ ctx.bake.g_rest
        if name == "tbn_scaled":
            h = h * (_norm(ctx.frame.n) / _norm(ctx.bake.rest_n))[:, None, None]
        return h
    raise KeyError(name)


@dataclass
class Context:
    rig: Rig
    mesh: Mesh
    bake: Bake
    frame: Frame
    d: np.ndarray
    c_true: np.ndarray = field(default=None)


def evaluate(ctx: Context, name: str, *, reference: np.ndarray | None = None) -> np.ndarray:
    """Per-vertex world-space error of method `name` against `reference` (default: x_pre with ctx.d)."""
    ref = ground_truth(ctx.frame, ctx.d) if reference is None else reference
    delta = METHODS[name](ctx)
    return np.linalg.norm(world_of(ctx.frame, delta) - ref, axis=1)


def svd_worst(ctx: Context, name: str) -> np.ndarray:
    """Per-vertex attainable worst-case world error for |D| = |ctx.d_j|: |D_j| * sigma_max(L_M (H_j - G_j))."""
    h = operator(name, ctx)
    e = ctx.frame.m[:3, :3] @ (h - ctx.frame.g)
    smax = np.linalg.svd(e, compute_uv=False)[:, 0]
    return smax * np.linalg.norm(ctx.d, axis=1)


# --------------------------------------------------------------------------------------------- S3 transport


def s3_error(rig: Rig, mesh: Mesh, world, rot, d_lo, d_hi, s, *, hypothesis="H1", p2="same",
             expression=1.0, zero_tangent_morph=True, tangent_dtype=np.float64) -> np.ndarray:
    """S3: interval variant with position p + d_lo and tangent channel d_hi - d_lo; shader adds s * t'."""
    transport = (d_hi - d_lo).astype(tangent_dtype).astype(np.float64)
    variant = Mesh(p=mesh.p + d_lo, n=mesh.n, t=transport, tw=mesh.tw, weights=mesh.weights, e=mesh.e,
                   en=mesh.en, et=None if zero_tangent_morph else mesh.et)
    frame = skin(rig, variant, world, rot, hypothesis=hypothesis, p2=p2, expression=expression)
    approx = world_of(frame, s[:, None] * frame.t)
    reference_frame = skin(rig, mesh, world, rot, hypothesis=hypothesis, p2="same", expression=expression)
    ref = ground_truth(reference_frame, d_lo + s[:, None] * (d_hi - d_lo))
    return np.linalg.norm(approx - ref, axis=1)


# --------------------------------------------------------------------------------------------- analysis helpers


def s2_two_bone_f(chi: np.ndarray, rho: float) -> np.ndarray:
    """Relative S2 error (per |beta||n x t| and per unit scale) for a 2-bone blend, derived analytically.

    The blend (1-w)I + wR(phi, a) equals R(psi, a) (rho P_perp + P_a) with rho = |(1-w) + w e^{i phi}|.
    chi is the angle between n x t and the relative rotation axis a.
    """
    q = (rho * rho * np.cos(chi) ** 2 + np.sin(chi) ** 2) ** 0.25
    along = np.cos(chi) * (1.0 - rho ** 1.5 / q)
    across = np.sin(chi) * (rho - np.sqrt(rho) / q)
    return np.sqrt(along * along + across * across)


def blend_rho(w: float, phi_deg: float) -> float:
    phi = np.deg2rad(phi_deg)
    return float(abs((1.0 - w) + w * np.exp(1j * phi)))


def s2_two_bone_fmax(w: float, phi_deg: float, samples: int = 20001) -> float:
    chi = np.linspace(0.0, np.pi / 2, samples)
    return float(s2_two_bone_f(chi, blend_rho(w, phi_deg)).max())


def stats(err: np.ndarray) -> dict[str, float]:
    err = np.asarray(err, dtype=float)
    finite = np.isfinite(err)
    if not finite.all():
        return {"max": float("nan"), "mean": float("nan"), "rmse": float("nan"), "p95": float("nan"),
                "p99": float("nan"), "nonfinite": int((~finite).sum())}
    return {"max": float(err.max()), "mean": float(err.mean()), "rmse": float(np.sqrt((err ** 2).mean())),
            "p95": float(np.percentile(err, 95)), "p99": float(np.percentile(err, 99)), "nonfinite": 0}


# --------------------------------------------------------------------------------------------- sigma estimators for S1


def sigma_estimates(ctx: Context, y_rest: np.ndarray) -> dict[str, np.ndarray]:
    """Candidate runtime scale estimates c_hat(t) for S1 (per vertex), from quantities a vertex shader can read."""
    n_len = ctx.bake.n_len
    t_len = np.linalg.norm(ctx.mesh.t, axis=1)
    b_len = np.linalg.norm(np.cross(ctx.mesh.n, ctx.mesh.t), axis=1)
    fn = _norm(ctx.frame.n) / n_len
    ft = _norm(ctx.frame.t) / t_len
    area = np.sqrt(_norm(np.cross(ctx.frame.n, ctx.frame.t)) / b_len)
    pos = np.sum(ctx.frame.y * y_rest, axis=1) / np.sum(y_rest * y_rest, axis=1)
    return {"normal_length": fn, "tangent_length": ft, "mean_nt": 0.5 * (fn + ft), "sqrt_area": area,
            "position_ratio": pos}
