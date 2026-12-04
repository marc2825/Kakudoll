#!/usr/bin/env python3
"""外観・形状 GPU Runtime の検証結果（docs/experiments/APPEARANCE_GPU_VALIDATION.md）を CSV から再判定する。
事前登録の閾値で PASS/FAIL を出し、保存済み verdicts.txt と一致するかを確かめる。Unity Editor の結果で、VRChat の証拠ではない。

    python3 scripts/check_appearance_gpu_results.py experiments/AppearanceGpu/results/<dir> [--write]
"""
from __future__ import annotations

import csv
import json
import sys
from pathlib import Path


def rows(path: Path):
    with path.open(newline="", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def worst(values) -> float:
    """最大値。NaNが1つでもあればNaNを返す（Pythonのmax()は並び順によってNaNを落とすため）。NaNとの比較は偽なので判定はFAILになる。"""
    values = [float(v) for v in values]
    if any(v != v for v in values):
        return float("nan")
    return max(values)


def verdicts(root: Path) -> list[str]:
    out = []
    geometry = rows(root / "geometry.csv")
    rigid = worst(r["max_error_mm"] for r in geometry)
    single = [r for r in geometry if r["camera"] == "single"]
    neutral = worst(r["neutral_max_m"] for r in single)
    moved = max(int(r["nonrigid_moved"]) for r in single)
    same = worst(r["max_error_mm"] for r in geometry if r["camera"].startswith("same-frame"))
    report = json.loads((root / "build-report.json").read_text(encoding="utf-8"))
    out.append(f"G1 {'PASS' if rigid <= 0.1 else 'FAIL'} max {rigid:.5f} mm (threshold 0.1 mm, {len(geometry)} rows, 4 poses)")
    out.append(f"G1-n {'PASS' if neutral <= 1e-6 else 'FAIL'} max {neutral:.3e} m outside support (threshold 1e-6 m)")
    out.append(f"G1-x {'PASS' if moved == 0 and report['excludedNonRigidVertices'] > 0 else 'FAIL'} moved {moved}, reported excluded {report['excludedNonRigidVertices']}")
    lut = rows(root / "appearance-lut.csv")
    for samples, value_limit in (("256", 2e-3), ("1024", None)):
        values = [float(r["max_abs_error"]) for r in lut if r["samples"] == samples and r["kind"] == "value"]
        switch = [float(r["switch_error_deg"]) for r in lut if r["samples"] == samples and r["kind"] == "visibility"]
        sw_limit = 180.0 / int(samples) + 0.01
        if value_limit is not None:
            out.append(f"A1 {'PASS' if worst(values) <= value_limit else 'FAIL'} {samples} samples max {worst(values):.3e} (threshold {value_limit})")
        else:
            out.append(f"A1-{samples} RECORDED max {worst(values):.3e} (predicted <= 5e-4: {'AS PREDICTED' if worst(values) <= 5e-4 else 'NOT AS PREDICTED'})")
        out.append(f"A2 {'PASS' if worst(switch) <= sw_limit else 'FAIL'} {samples} samples switch error {worst(switch):.3f} deg (threshold {sw_limit:.3f})")
        frame = [float(r["max_abs_error"]) for r in lut if r["samples"] == samples and r["kind"].startswith("same-frame")]
        if samples == "256":
            out.append(f"A3 {'PASS' if worst(frame) <= 2e-3 and same <= 0.1 else 'FAIL'} same-frame 3 cameras: appearance {worst(frame):.3e}, geometry {same:.5f} mm")
    cpu = rows(root / "cpu-per-camera.csv")
    per = [r for r in cpu if r["mode"] == "PerCameraAppearance"]
    ok = all(int(r["observed_r"]) >= 253 and ((int(r["observed_g"]) <= 2) if r["expected_red"] == "True" else (int(r["observed_g"]) >= 253)) for r in per)
    out.append(f"A4 {'PASS' if ok else 'FAIL'} CPU per-camera appearance (Camera.Render sequence in Editor; real-frame PlayMode NOT RUN)")
    single_cam = [r for r in cpu if r["mode"] == "SingleCamera"]
    same_colour = len({(r["observed_r"], r["observed_g"], r["observed_b"]) for r in single_cam}) == 1
    out.append(f"A5 RECORDED single camera mode: all cameras show the evaluation camera's state ({'AS PREDICTED' if same_colour else 'NOT AS PREDICTED'})")
    perf = rows(root / "performance.csv")
    on = [float(r["median"]) for r in perf if r["config"].startswith("kakudoll-hooks-on")]
    off = [float(r["median"]) for r in perf if r["config"].startswith("kakudoll-hooks-off")]
    out.append(f"P1 RECORDED render+sync median of medians on {sorted(on)[2]:.1f} us, off {sorted(off)[2]:.1f} us (range on {min(on):.1f}-{max(on):.1f}, off {min(off):.1f}-{max(off):.1f}; difference not resolved by this method)")
    gc_ok = all(" gc 0" in r["config"] for r in perf if r["measure"] == "cpu-binder-apply")
    for tracks in ("8", "32", "64"):
        med = sorted(float(r["median"]) for r in perf if r["config"].startswith(f"tracks {tracks} "))
        out.append(f"P2 RECORDED binder Apply {tracks} tracks median {med[2]:.1f} us (5 repeats x 2000)")
    out.append(f"P2-gc {'PASS' if gc_ok else 'FAIL'} steady-state GC 0 byte")
    demo = root / "demo-cpu-vs-gpu.csv"
    if demo.exists():
        d = rows(demo)
        mean = worst(r["mean_abs"] for r in d)
        p99 = max(int(r["p99_abs"]) for r in d)
        out.append(f"I5 {'PASS' if mean <= 2 and p99 <= 32 else 'FAIL'} demo CPU vs GPU over {len(d)} yaws: worst mean {mean:.4f}/255, worst p99 {p99}/255 "
                   f"(thresholds 2 and 32), worst single pixel {max(int(r['max_abs']) for r in d)}/255")
    return out


def main() -> int:
    if len(sys.argv) < 2:
        print(__doc__)
        return 2
    root = Path(sys.argv[1])
    lines = verdicts(root)
    text = "\n".join(lines) + "\n"
    saved = root / "verdicts.txt"
    if "--write" in sys.argv:
        saved.write_text(text, encoding="utf-8")
    elif not saved.exists() or saved.read_text(encoding="utf-8") != text:
        print("FAIL: recomputed verdicts differ from verdicts.txt")
        print(text)
        return 1
    fails = [l for l in lines if l.split(" ")[1] == "FAIL"]
    print(("FAIL" if fails else "PASS") + f": {len(lines)} verdicts recomputed from CSV match verdicts.txt (Unity Editor, not VRChat client evidence)")
    return 1 if fails else 0


if __name__ == "__main__":
    raise SystemExit(main())
