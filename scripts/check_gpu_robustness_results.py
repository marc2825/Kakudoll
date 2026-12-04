#!/usr/bin/env python3
"""GPU Runtime の形状の頑健性の試験（docs/experiments/GPU_ROBUSTNESS.md）の保存済み CSV から、事前登録の基準で判定し直す。

  python3 scripts/check_gpu_robustness_results.py <results-dir> [--write]

--write なしでは、計算した判定と保存済みの verdicts.txt が一致するかを確かめる（一致しなければ終了 code 1）。
Unity Editor の結果で、VRChat クライアントの証拠ではない。
"""
from __future__ import annotations

import csv
import sys
from pathlib import Path

# 試験コード（KakudollGpuRobustnessTests）の定数と同じ値。
PROPERTY_SEEDS = 200
LUT_THRESHOLD = 2e-3
COVERAGE_THRESHOLD = 5


def rows(path: Path):
    with path.open(newline="", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def nan_max(values) -> float:
    """最大値。NaN が 1 つでもあれば NaN（Python の max() は並び順によって NaN を落とすため）。"""
    values = [float(v) for v in values]
    if any(v != v for v in values):
        return float("nan")
    return max(values)


def verdicts(directory: Path) -> list[str]:
    out = []
    prop = rows(directory / "robustness-property.csv")
    ratio = nan_max(r["max_ratio"] for r in prop)
    error = nan_max(r["max_error_mm"] for r in prop)
    nan = sum(int(r["nan"]) for r in prop)
    mismatch = sum(int(r["eligibility_mismatch"]) for r in prop)
    crossing = sum(1 for r in prop if float(r["support_end"]) > 180)
    ok = len(prop) == PROPERTY_SEEDS and ratio == ratio and ratio <= 1 and nan == 0 and mismatch == 0
    out.append(f"P {'PASS' if ok else 'FAIL'} seeds={len(prop)} max_error_mm={error:.6g} max_ratio={ratio:.6g} nan={nan} "
               f"eligibility_mismatch={mismatch} supports_crossing_180={crossing}")
    lut = rows(directory / "robustness-lut-binder.csv")
    worst = nan_max(r["error"] for r in lut)
    out.append(f"MT8 {'PASS' if worst == worst and worst <= LUT_THRESHOLD else 'FAIL'} max={worst:.6g} threshold={LUT_THRESHOLD} rows={len(lut)}")
    cov = rows(directory / "liltoon-coverage.csv")[0]
    effect, agree, broken = int(cov["effect_px"]), int(cov["cpu_gpu_px"]), int(cov["hook_off_px"])
    ok = effect > COVERAGE_THRESHOLD * 4 and agree <= COVERAGE_THRESHOLD and broken > COVERAGE_THRESHOLD
    out.append(f"C-lil+NC6 {'PASS' if ok else 'FAIL'} effect={effect}px cpu_gpu={agree}px hook_off={broken}px threshold={COVERAGE_THRESHOLD}px")
    return out


def main() -> int:
    if len(sys.argv) < 2:
        print(__doc__)
        return 2
    directory = Path(sys.argv[1])
    lines = verdicts(directory)
    text = "\n".join(lines) + "\n"
    saved = directory / "verdicts.txt"
    if "--write" in sys.argv:
        saved.write_text(text, encoding="utf-8")
    print(text, end="")
    if not saved.exists() or saved.read_text(encoding="utf-8") != text:
        print("FAIL: recomputed verdicts differ from verdicts.txt")
        return 1
    fails = [l for l in lines if " FAIL " in f" {l} "]
    print(("FAIL" if fails else "PASS") + ": verdicts recomputed from CSV match verdicts.txt (Unity Editor, not VRChat client evidence)")
    return 1 if fails else 0


if __name__ == "__main__":
    raise SystemExit(main())
