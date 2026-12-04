#!/usr/bin/env python3
"""Re-check the committed P4 Unity Editor preflight evidence: SHA256SUMS, then decode every card image and every first-person
emulation image again and apply the same checks as experiments/VRCClientValidationP4/collect_preflight_p4.py.

    python3 scripts/check_client_p4_preflight.py experiments/VRCClientValidationP4/results/2026-12-04-unity2022.3.22f1-preflight-r4
"""
from __future__ import annotations

import hashlib
import json
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "experiments/VRCClientValidationP3"))
sys.path.insert(0, str(REPO / "experiments/VRCClientValidationP4"))
import card_p3 as card  # noqa: E402
from collect_preflight_p3 import check_marker  # noqa: E402
from collect_preflight_p4 import check_card_image, check_first_person  # noqa: E402


def main() -> int:
    folder = Path(sys.argv[1])
    problems = []
    for line in (folder / "SHA256SUMS").read_text().splitlines():
        digest, name = line.split("  ", 1)                    # results/<run>/<file>, relative to the experiment root
        if hashlib.sha256((folder.parents[1] / name).read_bytes()).hexdigest() != digest:
            problems.append("hash " + name)
    preflight = json.loads((folder / "preflight-p4.json").read_text(encoding="utf-8-sig"))
    for image in preflight["images"]:
        decoded = card.decode_image(card.read_png(folder / image["file"]))
        problems += [image["file"] + ": " + p for p in check_card_image(image, decoded, preflight["expected"])]
    first_person = preflight.get("first_person", [])
    for view in first_person:
        found = card.decode_all(card.read_png(folder / view["file"]))
        problems += [view["file"] + ": " + p for p in check_first_person(view, found, preflight["expected"])]
    for marker in preflight.get("markers", []):
        problems += check_marker(card.read_png(folder / marker["file"]), dict(marker))
    summary = json.loads((folder / "summary.json").read_text())
    if not summary.get("pass") or summary.get("failed") != 0 or not first_person:
        problems.append("summary is not PASS")
    print("\n".join(problems) if problems else
          f"PASS: {len(preflight['images'])} preflight cards and {len(first_person)} first-person views re-decoded, "
          f"{len(preflight.get('markers', []))} marker images re-measured")
    return 1 if problems else 0


if __name__ == "__main__":
    raise SystemExit(main())
