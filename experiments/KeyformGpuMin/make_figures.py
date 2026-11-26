#!/usr/bin/env python3
"""Figures from the saved Unity results (no Unity needed). Output: experiments/KeyformGpuMin/figures/*.svg

    python3 experiments/KeyformGpuMin/make_figures.py experiments/KeyformGpuMin/results/2026-11-26-unity2022.3.22f1
"""
from __future__ import annotations

import csv
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "SkinningMath"))
import svgplot  # noqa: E402


def rows(path: Path):
    with open(path, encoding="utf-8") as f:
        return list(csv.DictReader(f))


def main() -> int:
    root = Path(sys.argv[1])
    out = HERE / "figures"
    out.mkdir(exist_ok=True)
    perf = [r for r in rows(root / "perf_player_gpuskin.csv")
            if r["format"] == "RGBAHalf" and r["fetch"] == "load2" and r["layout"] == "Reorder"]
    series = []
    for keys in ("5", "16"):
        for frac in ("0.1", "1"):
            pts = sorted((int(r["vertices"]) / 1000, float(r["batched_us_per_draw_diff"])) for r in perf
                         if r["keys"] == keys and r["fraction"].startswith(frac))
            series.append((f"{keys} keys, {int(float(frac) * 100)}% affected", pts))
    svgplot.line_chart(out / "fig_perf_added_gpu_time.svg", series, title="Added GPU time of S1 + delta texture per draw (Windows Player)",
                       xlabel="vertices (thousands)", ylabel="added time per draw (microseconds)",
                       note="RTX 3060 Ti, D3D11, GPU skinning, RGBAHalf, Load x2, reordered. 64 draws per sync. Data: perf_player_gpuskin.csv")
    c3 = [r for r in rows(root / "c3_strand.csv") if r["context"].endswith("on") and "Scale2" not in r["pose"]]
    series = []
    for m, label in (("S1_headframe", "S1 Head-frame"), ("TBN_scaled", "TBN orthonormal + scale"), ("S2", "S2 Skinned-frame"), ("S3", "S3 transport")):
        pts = []
        for phi in ("10", "30", "60"):
            v = [float(r["max_err_m"]) * 1000 for r in c3 if r["method"] == m and r["phi_deg"] == phi]
            if v:
                pts.append((float(phi), max(v)))
        series.append((label, pts))
    svgplot.line_chart(out / "fig_c3_strand_max_error.svg", series, title="Hair strand on the GPU: max error vs relative rotation (10 mm delta)",
                       xlabel="Hair1 rotation relative to Head (deg)", ylabel="max position error (mm, log)", logy=True,
                       note="Unity 2022.3.22f1, GPU skinning. GPU values match the E0 prediction within 3e-7 m. Data: c3_strand.csv")
    print("figures written to", out)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
