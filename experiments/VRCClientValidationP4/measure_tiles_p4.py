#!/usr/bin/env python3
"""Measure the header tile colours (S1 and negative control) of every decoded card from the image pixels.

The attestation asks for the colour of the S1 tile (cyan: the S1 displacement came out as expected) and of the negative-control tile
(it must be magenta; cyan would mean a broken shader or a fallback is faking a pass, and the visual items of that capture are void).
The card shader draws both above the data grid (ClientP3Card.cginc: header rows 0-6, S1 tile cells 24-28, negative tile 28-32).
This finds the cards with the P3 decoder, maps those cells into the image, and classifies 25 points per tile.
Only pixels are read: no PNG text chunks (VRChat photos carry the author and the world there).

    python3 experiments/VRCClientValidationP4/measure_tiles_p4.py capture1.png [capture2.png ...] [--out tiles.json]
"""
from __future__ import annotations

import argparse
import hashlib
import json
import sys
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "VRCClientValidationP3"))
import card_p3 as card  # noqa: E402

HEADER_ROWS = 6                                   # header rows above the 38 x 28 grid (grid y = -6 .. 0)
TILES = {"s1": (24, 28), "negative": (28, 32)}    # header cells in x
CORNER_NAMES = ("red", "green", "blue", "yellow")


def colour_name(rgb) -> str:
    r, g, b = (float(v) for v in rgb)
    if r > 120 and b > 120 and g < 0.5 * min(r, b):
        return "magenta"
    if g > 120 and b > 120 and r < 0.5 * min(g, b):
        return "cyan"
    return "other"


def tile_colours(image: np.ndarray, corners: dict) -> dict:
    h = card.homography([card.CORNERS[n] for n in CORNER_NAMES], [corners[n] for n in CORNER_NAMES])
    rgb = np.asarray(image, np.float64)[..., :3]
    out = {}
    for tile, (x0, x1) in TILES.items():
        xs, ys = np.meshgrid(np.linspace(x0 + 0.8, x1 - 0.8, 5), np.linspace(-HEADER_ROWS + 0.8, -0.8, 5))
        px, py = card.apply(h, xs.ravel(), ys.ravel())
        names = []
        for x, y in zip(px, py):
            xi, yi = int(x), int(y)
            names.append(colour_name(rgb[yi, xi]) if 0 <= yi < rgb.shape[0] and 0 <= xi < rgb.shape[1] else "outside")
        agreed = names.count(names[0]) == len(names)
        out[tile] = names[0] if agreed else "mixed"
        out[tile + "_points"] = {n: names.count(n) for n in sorted(set(names))}
    return out


def measure(path: Path) -> dict:
    image = card.read_png(path)
    cards = []
    for result in card.decode_all(image):
        cards.append({"card_id": result["payload"]["card_id"], "mirrored": result["mirrored"], **tile_colours(image, result["corners"])})
    cards.sort(key=lambda c: (c["card_id"], c["mirrored"]))
    return {"file": path.name, "sha256": hashlib.sha256(path.read_bytes()).hexdigest(), "cards": cards}


def summary(images: list[dict]) -> dict:
    cards = [c for image in images for c in image["cards"]]
    s1 = sorted({c["s1"] for c in cards})
    negative = sorted({c["negative"] for c in cards})
    return {"cards_measured": len(cards), "s1_tile_colour": s1[0] if len(s1) == 1 else None,
            "negative_tile_colour": negative[0] if len(negative) == 1 else None, "s1_seen": s1, "negative_seen": negative}


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("png", type=Path, nargs="+")
    p.add_argument("--out", type=Path)
    a = p.parse_args()
    images = [measure(path) for path in a.png]
    result = {"method": "header tiles sampled at 25 points each on every decoded card (pixels only)", "images": images,
              "summary": summary(images)}
    text = json.dumps(result, indent=2, ensure_ascii=False)
    if a.out:
        a.out.write_text(text + "\n", encoding="utf-8")
    print(json.dumps(result["summary"]))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
