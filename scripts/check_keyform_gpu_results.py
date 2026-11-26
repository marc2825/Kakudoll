#!/usr/bin/env python3
"""E1・E2・C3（experiments/KeyformGpuMin）の保存済み結果を、CSVから事前登録の基準で判定し直す。NumPy不要。

基準は experiments/KeyformGpuMin/PREREGISTRATION.md と同じ。判定は PASS / FAIL / AS PREDICTED / RECORDED /
NOT RUN。FAIL を含んでも checker 自体は「判定を再現できたか」で終了コードを決める（入力欠損・不整合なら 1）。
SHA256SUMS の照合は run_license_free_checks.py が行う。

使い方: python3 scripts/check_keyform_gpu_results.py experiments/KeyformGpuMin/results/<dir> [--expect-saved]
  --expect-saved: 結果フォルダの checker_output.txt（記録時の判定）と、今回再計算した判定が一字一句同じかを確かめる。
"""
from __future__ import annotations

import csv
import json
import math
import sys
from pathlib import Path

MM01 = 1e-4   # 0.1 mm
OFF = 1e-5
P2_REL = 1e-5
SIGMA = 1e-4


def load(root: Path, name: str) -> list[dict]:
    """name.csv, or (when absent) every name_player_*.csv of a Player-only results folder."""
    paths = [root / name] if (root / name).exists() else sorted(root.glob(name.replace(".csv", "_player_*.csv")))
    rows: list[dict] = []
    for path in paths:
        with open(path, encoding="utf-8") as f:
            rows += list(csv.DictReader(f))
    return rows


def num(v) -> float:
    try:
        return float(v)
    except (TypeError, ValueError):
        return math.nan


def main() -> int:
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    expect_saved = "--expect-saved" in sys.argv[1:]
    if len(args) != 1:
        print(__doc__)
        return 2
    root = Path(args[0])
    out: list[tuple[str, str, str]] = []
    problems: list[str] = []

    def verdict(hid, ok, detail, status_ok="PASS", status_bad="FAIL"):
        out.append((hid, status_ok if ok else status_bad, detail))

    acc = load(root, "e1_accuracy.csv")
    if not acc:
        problems.append("e1_accuracy.csv missing or empty")
    data = [r for r in acc if r["variant"] != "non_destructive"]
    main_rows = [r for r in data if r["class"] == "main" and r["pose_class"] == "main"]
    if main_rows:
        w = max(max(num(r["max_err_affected_m"]), num(r["max_err_unaffected_m"])) for r in main_rows)
        specs = sorted({r["spec"] for r in main_rows})
        ctx = sorted({r["context"] for r in main_rows})
        verdict("G1-1", w <= MM01, f"S1 + delta texture, all main variants/poses/yaws ({len(main_rows)} aggregated rows, specs {', '.join(specs)}, "
                f"{', '.join(ctx)}): max {w * 1000:.4f} mm (<= 0.1 mm)")
        for spec in specs:
            for fetch in ("load2", "bilinear"):
                for fmt in ("RGBAFloat", "RGBAHalf"):
                    rr = [r for r in main_rows if r["spec"] == spec and r["fetch"] == fetch and r["format"] == fmt]
                    if rr:
                        out.append(("G1-1 detail", "RECORDED", f"{spec} {fmt} {fetch}: max {max(max(num(r['max_err_affected_m']), num(r['max_err_unaffected_m'])) for r in rr) * 1000:.4f} mm"))
        k = [r for r in main_rows if r["region"] == "key"]
        verdict("G1-2", max(num(r["max_err_affected_m"]) for r in k) <= MM01, f"key yaws: max {max(num(r['max_err_affected_m']) for r in k) * 1000:.4f} mm")
        o = [r for r in main_rows if r["region"] == "outside"]
        mo = max(num(r["max_off_diff_m"]) for r in o)
        verdict("G1-4", mo <= OFF, f"outside the support: max |Keyform - OFF| {mo:.3e} m (<= 1e-5 m)")
        wr = [r for r in main_rows if r["spec"].startswith("wrap")]
        if wr:
            ww = max(max(num(r["max_err_affected_m"]), num(r["max_err_unaffected_m"])) for r in wr)
            verdict("G1-5", ww <= MM01, f"support [120, 240] crossing +-180: max {ww * 1000:.4f} mm")
        else:
            out.append(("G1-5", "NOT RUN", "no wrap spec rows"))
    extra = [r for r in data if r["class"] == "main" and r["pose_class"] == "extra"]
    if extra:
        we = max(num(r["max_err_affected_m"]) for r in extra)
        out.append(("G1-extra", "RECORDED", f"extra pose (expression normals at 50% weight, outside G1-1): max {we * 1000:.4f} mm"))
    nd = [r for r in acc if r["variant"] == "non_destructive"]
    verdict("G1-6", bool(nd) and all(r["region"] == "UNCHANGED" for r in nd), f"source Mesh + Material fingerprints: {len(nd)} checks, "
            f"{sum(r['region'] == 'UNCHANGED' for r in nd)} unchanged")
    ctrl = [r for r in data if r["class"] == "control" and r["pose_class"] == "main"]
    ns = [r for r in ctrl if r["variant"].startswith("NoSigma") and r["pose"] in ("Scale05", "Scale2") and r["region"] != "outside"]
    if ns:
        m = min(num(r["max_err_affected_m"]) for r in ns)
        verdict("G1-n1", m > MM01, f"no-sigma control at avatar scale 0.5 / 2: smallest max error {m * 1000:.3f} mm (> 0.1 mm)")
    nk = [r for r in ctrl if r["variant"].startswith("NoK") and r["region"] != "outside" and r["spec"].startswith("misaligned")]
    if nk:
        m = min(num(r["max_err_affected_m"]) for r in nk)
        verdict("G1-n2", m > MM01, f"no-K control on the misaligned head (all main poses, as preregistered): smallest max error {m * 1000:.4f} mm (> 0.1 mm)")
        m2 = min(num(r["max_err_affected_m"]) for r in nk if r["pose"] != "Scale1e4")
        out.append(("G1-n2 post-hoc", "RECORDED", f"excluding avatar scale 1e-4 (where the whole delta is 10 mm x 1e-4 = 0.001 mm): smallest max error {m2 * 1000:.3f} mm"))
    fl = [r for r in ctrl if r["variant"].startswith("FableLiteral") and r["region"] != "outside"]
    if fl:
        m = min(num(r["max_err_affected_m"]) for r in fl)
        verdict("G1-F", m > MM01, f"literal sketch (K with c_bind = 100, sigma = |n'|) on the x100 rig, all main poses: smallest max error {m * 1000:.4f} mm",
                "AS PREDICTED", "NOT AS PREDICTED")
        m2 = min(num(r["max_err_affected_m"]) for r in fl if r["pose"] != "Scale1e4")
        mx = max(num(r["max_err_affected_m"]) for r in fl)
        out.append(("G1-F post-hoc", "RECORDED", f"excluding avatar scale 1e-4: smallest max error {m2 * 1000:.1f} mm; largest {mx * 1000:.1f} mm (10 mm delta)"))
    cont = [r for r in load(root, "e1_continuity.csv") if r["variant"].startswith("S1_")]
    if cont:
        j = max(num(r["max_gpu_jump_m"]) for r in cont)
        verdict("G1-3", j <= MM01, f"boundary +-0.001 deg: max GPU jump {j * 1000:.5f} mm over {len(cont)} pairs")
    bp = load(root, "bilinear_precision_editor.csv")
    qmax = max((num(r["max_abs_weight_error"]) for r in bp), default=math.nan)
    bil = load(root, "e1_bilinear_vs_load.csv")
    for fmt in ("RGBAFloat", "RGBAHalf"):
        rr = [r for r in bil if r["format"] == fmt]
        if not rr:
            continue
        small = max(num(r["max_diff_where_delta_le_10mm_m"]) for r in rr)
        ratio = max(num(r["max_ratio_diff_over_delta"]) for r in rr)
        verdict(f"G1-7 claim {fmt}", small <= 2e-5, f"bilinear vs Load x2 where |delta d| <= 10 mm: max {small * 1000:.4f} mm (claim: <= 0.02 mm)")
        verdict(f"G1-7 prediction {fmt}", ratio <= qmax, f"max diff / |delta d| = {ratio:.5f}; measured weight quantisation max |w - f| = {qmax:.5f}",
                "AS PREDICTED", "NOT AS PREDICTED")
    cams = load(root, "e1_multicamera.csv")
    mc = [r for r in cams if r["pose"] != "ExprFull50"]
    if mc:
        e = max(max(num(r["err_a_m"]), num(r["err_b_m"])) for r in mc)
        sep = [r for r in mc if num(r["ref_a_vs_b_max_m"]) >= 1e-3]
        mis = max((num(r["gpu_minus_ref_separation_m"]) for r in sep), default=math.nan)
        verdict("G1-8", e <= MM01 and bool(sep) and mis <= MM01, f"two cameras in one frame: max error {e * 1000:.4f} mm; "
                f"{len(sep)} rows with >= 1 mm reference separation, GPU separation mismatch max {mis * 1000:.5f} mm")
    for kind in ("gpuskin", "cpuskin"):
        perf = load(root, f"perf_player_{kind}.csv")
        if not perf:
            out.append((f"G1-9 {kind}", "NOT RUN", "no perf rows"))
            continue
        gc = max(num(r["gc_bytes_kf_loop"]) for r in perf)
        verdict(f"G1-9 {kind}", gc == 0, f"managed allocation during {len(perf)} x 90 measured frames: max {gc:.0f} bytes")
        gpu_rec = max(num(r["gpu_ns_kf_median"]) for r in perf)
        out.append((f"perf GPU recorder {kind}", "RECORDED" if gpu_rec > 0 else "NOT RUN",
                    "GPU Recorder / FrameTimingManager values" + (" present" if gpu_rec > 0 else " are 0 in the batch-mode Player (no swap chain); the batched-draw timing is used")))
    for name in ("e2_attributes_editor.csv", "e2_attributes_player_gpuskin.csv", "e2_attributes_player_cpuskin.csv"):
        rows = load(root, name)
        if not rows:
            out.append((f"E2 {name}", "NOT RUN", "missing"))
            continue
        tag = name.replace("e2_attributes_", "").replace(".csv", "")
        p1 = max(num(r["model_vs_H1"]) for r in rows)
        verdict(f"G2-P1 {tag}", p1 <= 1e-5, f"model matrix vs TRS(rootBone, 1): max component diff {p1:.3e} over {len(rows)} rows")
        for ctxv in sorted({r["context"] for r in rows}):
            rc = [r for r in rows if r["context"] == ctxv]
            n_same = max(num(r["normal_same_rel_max"]) for r in rc)
            bad_t = [r for r in rc if num(r["tangent_same_rel_max"]) > P2_REL]
            wmis = sum(int(num(r["tangent_w_mismatch"])) for r in rc)
            ok = n_same <= P2_REL and not bad_t and wmis == 0
            detail = f"{ctxv}: normal rel max {n_same:.2e}, tangent rows over 1e-5: {len(bad_t)}" + \
                     (f" ({', '.join(sorted({r['pose'] for r in bad_t}))})" if bad_t else "") + f", tangent.w mismatches {wmis}"
            verdict(f"G2-P2 {ctxv}", ok, detail)
            ratios = [(num(r["normal_len_ratio_single_min"]), num(r["normal_len_ratio_single_max"])) for r in rc
                      if not math.isnan(num(r["normal_len_ratio_single_min"])) and num(r["normal_len_ratio_single_min"]) < 1e300]
            lo = min(a for a, _ in ratios)
            hi = max(b for _, b in ratios)
            verdict(f"G2-sigma {ctxv}", 1 - SIGMA <= lo and hi <= 1 + SIGMA, f"|n'| / (c |n|) on single-bone rigid vertices in [{lo:.7f}, {hi:.7f}]")
            zero = [r for r in rc if r["pose"] in ("Scale1e4", "HeadScale0")]
            verdict(f"G2-zero {ctxv}", all(int(num(r["nonfinite"])) == 0 for r in zero), f"non-finite readbacks at Head scale 1e-4 / 0: "
                    f"{sum(int(num(r['nonfinite'])) for r in zero)}")
            fbx = [r for r in rc if r["fixture"] == "fbx_scale100" and r["pose"] == "Rest"]
            if fbx:
                out.append((f"G2-scale100 {ctxv}", "RECORDED", f"x100 rig at rest: mean |normalOS| on rigid vertices = {num(fbx[0]['normal_len_gpu_rigid_mean']):.4f}"))
            buf = sorted({r["skinned_buffer"] for r in rc})
            out.append((f"G2-path {ctxv}", "RECORDED", f"SkinnedMeshRenderer.GetVertexBuffer: {', '.join(buf)}"))
    for kind in ("gpu", "cpu"):
        xc = load(root, f"c3_crosscheck_editor_{kind}skin.csv")
        if not xc:
            out.append((f"C3 {kind}skin", "NOT RUN", "no cross-check CSV"))
            continue
        d1 = max(num(r["max_abs_err_diff_gpu_input_m"]) for r in xc if r.get("max_abs_err_diff_gpu_input_m"))
        d2 = max(num(r["max_abs_err_diff_ideal_m"]) for r in xc if r.get("max_abs_err_diff_ideal_m"))
        verdict(f"C3-1 {kind}skin", d1 <= 1e-5 and d2 <= 1e-5, f"|e_gpu - e_E0| max {d1:.2e} m (GPU-read inputs), {d2:.2e} m (ideal float64 inputs)")
        s3 = max(num(r["max_err_gpu_m"]) for r in xc if r["method"] == "S3")
        verdict(f"C3-2 {kind}skin", s3 <= 1e-5, f"S3 max error {s3 * 1000:.5f} mm (<= 0.01 mm)")
        bad = min(num(r["max_err_gpu_m"]) for r in xc if r["method"] == "S3_tangent_morph_kept")
        verdict(f"C3-3 {kind}skin", bad > MM01, f"S3 with the tangent-only morph kept: smallest max error {bad * 1000:.4f} mm (> 0.1 mm)")
    c3 = load(root, "c3_strand.csv")
    if c3:
        for m in ("S1_headframe", "S2", "TBN_scaled"):
            for phi in ("10", "30", "60"):
                rr = [r for r in c3 if r["method"] == m and r["phi_deg"] == phi and "on" in r["context"]]
                if rr:
                    out.append((f"C3 {m} phi {phi}", "RECORDED", f"max {max(num(r['max_err_m']) for r in rr) * 1000:.4f} mm (GPU skinning on)"))
    lines = [f"[{status}] {hid}: {detail}" for hid, status, detail in out]
    counts0: dict[str, int] = {}
    for _, st, _ in out:
        counts0[st] = counts0.get(st, 0) + 1
    lines.append("summary: " + ", ".join(f"{k} {v}" for k, v in sorted(counts0.items())))
    if expect_saved:
        saved = (root / "checker_output.txt").read_text(encoding="utf-8").strip().splitlines()
        if saved != lines:
            diff = [f"  saved:      {a}\n  recomputed: {b}" for a, b in zip(saved, lines) if a != b][:5]
            print("FAIL: recomputed verdicts differ from checker_output.txt\n" + "\n".join(diff))
            return 1
        print(f"PASS: {len(lines) - 1} recomputed verdicts match checker_output.txt ({lines[-1]})")
        return 0
    for line in lines:
        print(line)
    if problems:
        print("CHECKER PROBLEMS:")
        for p in problems:
            print("  " + p)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
