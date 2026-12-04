#!/usr/bin/env python3
"""Re-check the committed P3 Unity Editor preflight evidence: SHA256SUMS, then decode every card image again and apply the same
checks as experiments/VRCClientValidationP3/collect_preflight_p3.py (golden vector and live fields).

    python3 scripts/check_client_p3_preflight.py experiments/VRCClientValidationP3/results/2026-12-02-unity2022.3.22f1-preflight-r3
"""
from __future__ import annotations

import hashlib
import json
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "experiments/VRCClientValidationP3"))
import card_p3 as card  # noqa: E402
from collect_preflight_p3 import check_live, check_marker  # noqa: E402
from test_card_p3 import QuantisationTests  # noqa: E402


def main() -> int:
    folder = Path(sys.argv[1])
    problems = []
    for line in (folder / "SHA256SUMS").read_text().splitlines():
        digest, name = line.split("  ", 1)                    # results/<run>/<file>, relative to the experiment root
        if hashlib.sha256((folder.parents[1] / name).read_bytes()).hexdigest() != digest:
            problems.append("hash " + name)
    preflight = json.loads((folder / "preflight-p3.json").read_text(encoding="utf-8-sig"))
    for image in preflight["images"]:
        result = card.decode_image(card.read_png(folder / image["file"]))
        if not result["accepted"]:
            problems.append("not decoded " + image["file"])
        elif image["card"] == 29:
            if card.to_bytes(result["bits"]).hex() != QuantisationTests.REFERENCE_HEX:
                problems.append("golden " + image["file"])
        else:
            problems += [image["file"] + ": " + p for p in check_live(result["payload"], image, preflight["expected"])]
    for marker in preflight.get("markers", []):
        problems += check_marker(card.read_png(folder / marker["file"]), dict(marker))
    summary = json.loads((folder / "summary.json").read_text())
    if not summary.get("pass") or summary.get("failed") != 0:
        problems.append("summary is not PASS")
    print("\n".join(problems) if problems else f"PASS: {len(preflight['images'])} preflight cards re-decoded, {len(preflight.get('markers', []))} marker images re-measured")
    return 1 if problems else 0


if __name__ == "__main__":
    raise SystemExit(main())
