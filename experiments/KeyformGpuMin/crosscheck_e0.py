#!/usr/bin/env python3
"""C3 cross-check: predict the Unity GPU outputs of S1 / S2 / TBN / S3 on the hair strand with the E0 NumPy formulas.

Input: c3_dump.bin written by KfC3.cs (per vertex: bind n/t, rest G, weights; per sample: model matrix, Core delta D,
CPU pre-skin reference x_ref, exact G, CPU skinned y, and the GPU readbacks y', n', t' and the five method outputs).

Two predictions per method:
  * "gpu-input": the E0 formula fed with the GPU-read n', t', y' (isolates the shader arithmetic and storage).
  * "ideal": the E0 formula fed with the exact float64 G n, G t, y (what E0 alone predicts).
C3-1 passes when |e_gpu - e_pred| <= 1e-5 m per vertex for S1 / S2 / TBN (prediction = gpu-input and ideal).

Usage: python3 experiments/KeyformGpuMin/crosscheck_e0.py <c3_dump.bin> [--csv out.csv]
"""
from __future__ import annotations

import argparse
import csv
import struct
import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "SkinningMath"))
import skinning_math as sm  # noqa: E402

METHODS = ["S1_headframe", "S2", "TBN_scaled", "S3", "S3_tangent_morph_kept"]
TOL = 1e-5


def read(path: Path):
    b = path.read_bytes()
    off = 0

    def take(fmt):
        nonlocal off
        v = struct.unpack_from("<" + fmt, b, off)
        off += struct.calcsize("<" + fmt)
        return v

    magic, n, samples = take("iii")
    assert magic == 0x4B463343, "bad magic"
    (c_bind,) = take("d")
    q = np.array(take("9d")).reshape(3, 3)
    vert = np.dtype([("n", "<f8", 3), ("t", "<f8", 3), ("tw", "<f8"), ("g_rest", "<f8", 9), ("b0", "<i4"), ("w0", "<f8"),
                     ("b1", "<i4"), ("w1", "<f8"), ("rigid", "<i4")])
    head = np.frombuffer(b, dtype=vert, count=n, offset=off)
    off += vert.itemsize * n
    per = np.dtype([("d", "<f8", 3), ("ref", "<f8", 3), ("g", "<f8", 9), ("y_cpu", "<f8", 3), ("y_gpu", "<f8", 3),
                    ("n_gpu", "<f8", 3), ("t_gpu", "<f8", 3), ("out", "<f8", (5, 3))])
    out = []
    for _ in range(samples):
        name = b[off:off + 16].decode("ascii").strip()
        off += 16
        (yaw,) = take("d")
        model = np.array(take("16d")).reshape(4, 4)
        data = np.frombuffer(b, dtype=per, count=n, offset=off)
        off += per.itemsize * n
        out.append((name, yaw, model, data))
    assert off == len(b), "trailing bytes"
    return n, c_bind, q, head, out


def f32(x):
    return np.asarray(x, dtype=np.float32).astype(np.float64)


def predict(method, head, q, d, n1, t1, g_rest):
    nb, tb = head["n"], head["t"]
    if method == "S1_headframe":
        baked = f32(d @ q.T / np.linalg.norm(nb, axis=1)[:, None])
        return np.linalg.norm(n1, axis=1)[:, None] * baked
    if method == "S2":
        coef, b = sm.s2_coefficients(nb, tb, d)
        c = f32(np.c_[coef[:, 0], coef[:, 1], coef[:, 2] * np.sqrt(np.linalg.norm(b, axis=1))])
        bs = np.cross(n1, t1)
        return c[:, 0:1] * t1 + c[:, 1:2] * n1 + c[:, 2:3] * bs / np.sqrt(np.linalg.norm(bs, axis=1))[:, None]
    if method == "TBN_scaled":
        nr = np.einsum("nij,nj->ni", g_rest, nb)
        tr = np.einsum("nij,nj->ni", g_rest, tb)
        dr = np.einsum("nij,nj->ni", g_rest, d)
        f_rest = sm._orthonormal_frame(nr, tr)
        c = f32(np.einsum("nji,nj->ni", f_rest, dr) / np.linalg.norm(nr, axis=1)[:, None])
        f_now = sm._orthonormal_frame(n1, t1)
        return np.linalg.norm(n1, axis=1)[:, None] * np.einsum("nij,nj->ni", f_now, c)
    raise KeyError(method)


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("dump", type=Path)
    p.add_argument("--csv", type=Path)
    a = p.parse_args()
    n, c_bind, q, head, samples = read(a.dump)
    g_rest = head["g_rest"].reshape(n, 3, 3)
    rows = []
    worst = {"gpu_input": 0.0, "ideal": 0.0}
    for name, yaw, model, s in samples:
        g = s["g"].reshape(n, 3, 3)
        n_ideal = np.einsum("nij,nj->ni", g, head["n"])
        t_ideal = np.einsum("nij,nj->ni", g, head["t"])
        lm = model[:3, :3]

        def world(y, delta):
            return (y + delta) @ lm.T + model[:3, 3]
        for mi, m in enumerate(METHODS):
            gpu = s["out"][:, mi, :]
            e_gpu = np.linalg.norm(gpu - s["ref"], axis=1)
            row = {"pose": name, "yaw": round(yaw, 6), "method": m, "max_err_gpu_m": e_gpu.max()}
            if m in ("S1_headframe", "S2", "TBN_scaled"):
                pred_g = world(s["y_gpu"], predict(m, head, q, s["d"], s["n_gpu"], s["t_gpu"], g_rest))
                pred_i = world(s["y_cpu"], predict(m, head, q, s["d"], n_ideal, t_ideal, g_rest))
                e_pg = np.linalg.norm(pred_g - s["ref"], axis=1)
                e_pi = np.linalg.norm(pred_i - s["ref"], axis=1)
                row.update(max_err_pred_gpu_input_m=e_pg.max(), max_err_pred_ideal_m=e_pi.max(),
                           max_abs_err_diff_gpu_input_m=np.abs(e_gpu - e_pg).max(),
                           max_abs_err_diff_ideal_m=np.abs(e_gpu - e_pi).max(),
                           max_position_diff_gpu_input_m=np.linalg.norm(gpu - pred_g, axis=1).max())
                worst["gpu_input"] = max(worst["gpu_input"], row["max_abs_err_diff_gpu_input_m"])
                worst["ideal"] = max(worst["ideal"], row["max_abs_err_diff_ideal_m"])
            rows.append(row)
    if a.csv:
        keys = list(dict.fromkeys(k for r in rows for k in r))
        with open(a.csv, "w", newline="") as f:
            w = csv.DictWriter(f, fieldnames=keys, lineterminator="\n")
            w.writeheader()
            for r in rows:
                w.writerow({k: (f"{v:.6g}" if isinstance(v, float) else v) for k, v in r.items()})
    for r in rows:
        if r["yaw"] == rows[0]["yaw"] or True:
            pass
    s3 = max(r["max_err_gpu_m"] for r in rows if r["method"] == "S3")
    s3bad = min(r["max_err_gpu_m"] for r in rows if r["method"] == "S3_tangent_morph_kept")
    ok = worst["gpu_input"] <= TOL and worst["ideal"] <= TOL
    print(f"C3-1 {'PASS' if ok else 'FAIL'}: |e_gpu - e_pred| max {worst['gpu_input']:.3e} m (GPU inputs), "
          f"{worst['ideal']:.3e} m (ideal E0), tolerance {TOL:g}")
    print(f"C3-2 {'PASS' if s3 <= 1e-5 else 'FAIL'}: S3 max error {s3:.3e} m (<= 1e-5 m)")
    print(f"C3-3 {'PASS' if s3bad > 1e-4 else 'FAIL'}: S3 with the tangent morph kept min-of-max {s3bad:.3e} m (> 1e-4 m)")
    return 0 if ok and s3 <= 1e-5 and s3bad > 1e-4 else 1


if __name__ == "__main__":
    raise SystemExit(main())
