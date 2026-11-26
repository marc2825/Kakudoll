#!/usr/bin/env python3
"""E0（experiments/SkinningMath）の保存済み結果を、CSVから判定を再計算して検査する。NumPy不要。

summary.json の各判定（PASS / FAIL / AS PREDICTED など）が、同じフォルダのCSVから再計算した値と一致するかを見る。
閾値は experiments/SkinningMath/PREREGISTRATION.md と同じ。SHA256SUMS の照合は run_license_free_checks.py が行う。

使い方: python3 scripts/check_skinning_math_results.py experiments/SkinningMath/results/<dir>
"""
from __future__ import annotations

import csv
import json
import math
import sys
from pathlib import Path

EXACT = 1e-9
NEG = 1e-6


def rows(root: Path, name: str) -> list[dict]:
    with open(root / f"{name}.csv", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def num(v: str) -> float:
    return float(v)


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    root = Path(sys.argv[1])
    summary = json.loads((root / "summary.json").read_text(encoding="utf-8"))
    verdicts = {v["id"]: v for v in summary["verdicts"]}
    problems: list[str] = []

    def expect(hid: str, status: str, why: str):
        got = verdicts.get(hid, {}).get("status")
        if got != status:
            problems.append(f"{hid}: summary says {got!r}, recomputed {status!r} ({why})")

    s1 = rows(root, "s1_exactness")
    for r in s1:
        for k in ("max_error_m", "mean_error_m", "p99_error_m"):
            if not math.isfinite(num(r[k])):
                problems.append(f"s1_exactness: non-finite {k}")
    w = max(num(r["max_error_m"]) for r in s1 if r["method"] == "s1")
    expect("H-A1", "PASS" if w <= EXACT else "FAIL", f"S1 max {w:.3e}")
    ns = min(num(r["max_error_m"]) for r in s1 if r["method"] == "s1_no_sigma" and num(r["avatar_scale"]) != 1.0)
    expect("H-A1-n1", "PASS" if ns > NEG else "FAIL", f"no-sigma min {ns:.3e}")
    nk = min(num(r["max_error_m"]) for r in s1 if r["method"] == "s1_no_k" and num(r["avatar_scale"]) >= 0.5)
    expect("H-A1-n2", "PASS" if nk > NEG else "FAIL", f"no-K min {nk:.3e}")
    bad = [num(r["max_error_m"]) for r in s1 if r["method"] == "fable_literal" and abs(num(r["c_bind_last"]) - 1) > 1e-6
           and num(r["avatar_scale"]) >= 0.5]
    ok = [num(r["max_error_m"]) for r in s1 if r["method"] == "fable_literal" and abs(num(r["c_bind_last"]) - 1) < 1e-9]
    expect("H-A1-F", "AS PREDICTED" if min(bad) > NEG and max(ok) <= EXACT else "NOT AS PREDICTED", "literal sketch")

    sweep = rows(root, "two_bone_sweep")
    s3 = max(num(r["max"]) for r in sweep if r["method"] == "s3")
    expect("H-A3-1a", "PASS" if s3 <= EXACT else "FAIL", f"S3 max {s3:.3e}")
    single = max(num(r["max"]) for r in sweep if r["weight"] != "random" and num(r["weight"]) == 1.0 and r["method"] in ("s2", "tbn_scaled"))
    expect("H-A2-1", "PASS" if single <= EXACT else "FAIL", f"single bone max {single:.3e}")
    ratio = 0.0
    for r in sweep:
        if r["method"] in ("s1", "s1_oracle_scale") and num(r["analytic_bound_m"]) > 0 and num(r["max"]) > EXACT:
            ratio = max(ratio, num(r["max"]) / num(r["analytic_bound_m"]))
    if ratio > 1 + 1e-6:  # CSV keeps 6 significant digits
        problems.append(f"H-A1-b: head-frame error exceeds the bound in the CSV (ratio {ratio:.9f})")
    # rows whose error is at float64 rounding level (single bone: bound ~1e-18 m) are not bound checks
    s2b = max((num(r["max"]) / num(r["analytic_bound_m"])) for r in sweep
              if r["method"] == "s2" and num(r["analytic_bound_m"]) > 0 and num(r["max"]) > EXACT)
    if s2b > 1 + 1e-6:
        problems.append(f"S2 error exceeds the analytic 2-bone bound in the CSV (ratio {s2b:.9f})")

    so = rows(root, "second_order")
    pts = [(math.log(num(r["phi_deg"])), math.log(num(r["max_error_m"]))) for r in so
           if r["method"] == "s2" and 1 <= num(r["phi_deg"]) <= 5]
    n = len(pts)
    mx = sum(x for x, _ in pts) / n
    my = sum(y for _, y in pts) / n
    slope = sum((x - mx) * (y - my) for x, y in pts) / sum((x - mx) ** 2 for x, _ in pts)
    expect("H-A2-3", "PASS" if abs(slope - 2) <= 0.1 else "FAIL", f"slope {slope:.3f}")

    s3t = rows(root, "s3_transport")
    same = max(num(r["max"]) for r in s3t if r["condition"] == "same")
    expect("H-A3-1", "PASS" if same <= EXACT else "FAIL", f"S3 random LBS max {same:.3e}")
    nmin = min(num(r["max"]) for r in s3t if r["condition"] == "same-normalized")
    mmin = min(num(r["max"]) for r in s3t if r["condition"] == "keeps_tangent_morph")
    expect("H-A3-2", "PASS" if nmin > NEG and mmin > NEG else "FAIL", "S3 failure modes")

    obs = {r["model"]: (int(r["unobservable_gb_dim_min"]), int(r["unobservable_gb_dim_max"]))
           for r in rows(root, "d1_observability")}
    for model, dim in (("general 3x3 linear", 3), ("similarity c*R", 0), ("2-bone LBS, known w=0.3", 1),
                       ("2-bone LBS anchored (one bone rigid to root), known w=0.3", 0)):
        if obs.get(model) != (dim, dim):
            problems.append(f"d1_observability: {model} recorded {obs.get(model)}, expected ({dim}, {dim})")

    for v in summary["verdicts"]:
        if v["status"] not in ("PASS", "FAIL", "AS PREDICTED", "NOT AS PREDICTED", "RECORDED", "RECORDED (post-hoc split)",
                               "NOT RUN", "INCONCLUSIVE"):
            problems.append(f"unknown status {v['status']!r} for {v['id']}")
    if problems:
        print("FAIL")
        for p in problems:
            print("  " + p)
        return 1
    counts: dict[str, int] = {}
    for v in summary["verdicts"]:
        counts[v["status"]] = counts.get(v["status"], 0) + 1
    print("PASS: recomputed verdicts match summary.json (" + ", ".join(f"{k} {c}" for k, c in sorted(counts.items())) + ")")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
