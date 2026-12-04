#!/usr/bin/env python3
"""v0.4 の検証（docs/experiments/VIEW_EDITING_V04_VALIDATION.md）の保存済みCSVから、事前登録の基準で判定し直す。

  python3 scripts/check_view_editing_v04_results.py <results-dir> [--write]

--write なしでは、計算した判定と保存済みの verdicts.txt が一致するかを確かめる（一致しなければ終了code 1）。
"""
import csv
import json
import sys
from pathlib import Path

THRESHOLDS = {
    "G1-P": 0.1,          # mm
    "N1": 0.5,            # degree
    "N2-dot": 2e-3,
    "N2-length": 2e-3,
    "A1-P": 5e-3,
    "A2-P": 1e-3,         # 最近傍の行のhalfの差（0/1・one-hotは厳密）
    "L1": 0,              # /255
    "L2": 1,
    "L3-mean": 2,
    "L3-p99": 32,
    "L3-effect": 2,
}


def rows(path):
    with open(path, newline="", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def nan_max(values):
    """最大値。NaNが1つでもあればNaNを返す（Pythonのmax()は並び順によってNaNを落とすため）。"""
    values = [float(v) for v in values]
    if any(v != v for v in values):
        return float("nan")
    return max(values)


def verdicts(directory: Path):
    out = []
    geometry = rows(directory / "v04-geometry.csv")
    def worst(column):
        return nan_max(r[column] for r in geometry)
    for vid, column, key in (("G1-P", "max_error_mm", "G1-P"), ("N1", "normal_max_deg", "N1"),
                             ("N2-dot", "tangent_dot_max", "N2-dot"), ("N2-length", "tangent_length_max", "N2-length")):
        value = worst(column)
        ok = value == value and value <= THRESHOLDS[key]
        out.append(f"{vid} {'PASS' if ok else 'FAIL'} max={value:.6g} threshold={THRESHOLDS[key]}")
    lut = rows(directory / "v04-lut.csv")
    value = nan_max(r["max_abs_error"] for r in lut if r["kind"] == "value")
    nearest = nan_max(r["max_abs_error"] for r in lut if r["kind"] == "nearest")
    out.append(f"A1-P {'PASS' if value <= THRESHOLDS['A1-P'] else 'FAIL'} max={value:.6g} threshold={THRESHOLDS['A1-P']}")
    out.append(f"A2-P {'PASS' if nearest <= THRESHOLDS['A2-P'] else 'FAIL'} max={nearest:.6g} threshold={THRESHOLDS['A2-P']}")
    report = json.loads((directory / "v04-lut-report.json").read_text(encoding="utf-8"))
    r1 = any("Render Queue" in u for u in report["unsupported"])
    out.append(f"R1 {'PASS' if r1 else 'FAIL'} renderQueue reported unsupported on GPU")
    neutral = rows(directory / "liltoon-neutral.csv")
    l1 = nan_max(r["max"] for r in neutral)
    out.append(f"L1 {'PASS' if l1 <= THRESHOLDS['L1'] else 'FAIL'} max={l1:g} threshold={THRESHOLDS['L1']}")
    l2 = nan_max(r["max"] for r in rows(directory / "liltoon-out-of-support.csv"))
    out.append(f"L2 {'PASS' if l2 <= THRESHOLDS['L2'] else 'FAIL'} max={l2:g} threshold={THRESHOLDS['L2']}")
    for path in sorted(directory.glob("liltoon-gpu-cpu-*.csv")):
        r = rows(path)[0]
        mean, p99, effect = float(r["mean"]), float(r["p99"]), float(r["effect_mean"])
        ok = mean <= THRESHOLDS["L3-mean"] and p99 <= THRESHOLDS["L3-p99"] and effect > THRESHOLDS["L3-effect"]
        out.append(f"L3-L5 yaw={r['yaw']} {'PASS' if ok else 'FAIL'} mean={mean:.6g} p99={p99:g} effect_mean={effect:.6g}")
    return out


def main() -> int:
    if len(sys.argv) < 2:
        print(__doc__)
        return 2
    directory = Path(sys.argv[1])
    lines = verdicts(directory)
    saved = directory / "verdicts.txt"
    if "--write" in sys.argv:
        saved.write_text("\n".join(lines) + "\n", encoding="utf-8")
    text = "\n".join(lines)
    print(text)
    if not saved.exists() or saved.read_text(encoding="utf-8").strip() != text.strip():
        print("FAIL: recomputed verdicts differ from verdicts.txt")
        return 1
    if any(" FAIL " in f" {line} " for line in lines):
        print("NOTE: some verdicts are FAIL (recorded as measured)")
    print("PASS: verdicts recomputed from CSV match verdicts.txt")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
