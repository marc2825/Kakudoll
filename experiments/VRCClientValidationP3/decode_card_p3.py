#!/usr/bin/env python3
"""Decode every VLP3 card in a lossless PNG capture (NumPy only) and print JSON. Only CRC-valid cards are reported.

    python3 experiments/VRCClientValidationP3/decode_card_p3.py capture1.png [--out capture1.decoded.json]

Each card: card_id, mirrored (seen in a mirror), measured px per cell, and the decoded fields (physical units).
Judge the three captures with judge_captures_p3.py and the frozen CRITERIA.md. Do not export JPEG; crop is not needed.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import card_p3 as card  # noqa: E402


def decode(path: Path) -> dict:
    image = card.read_png(path)
    cards = []
    for result in card.decode_all(image):
        payload = {k: v for k, v in result["payload"].items() if not k.endswith("_q")}
        cards.append({"card_id": payload["card_id"], "mirrored": result["mirrored"], "px_per_cell": round(result["px_per_cell"], 2),
                      "equalised": bool(result.get("equalised")), "fields": payload, "word": card.to_bytes(result["bits"]).hex()})
    cards.sort(key=lambda c: (c["card_id"], c["mirrored"]))
    return {"file": path.name, "sha256": hashlib.sha256(path.read_bytes()).hexdigest(), "width": int(image.shape[1]),
            "height": int(image.shape[0]), "cards": cards, "decoder": "card_p3 VLP3 v%d" % card.VERSION}


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("png", type=Path)
    p.add_argument("--out", type=Path)
    a = p.parse_args()
    result = decode(a.png)
    text = json.dumps(result, indent=2)
    if a.out:
        a.out.write_text(text + "\n")
    print(text)
    return 0 if result["cards"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
