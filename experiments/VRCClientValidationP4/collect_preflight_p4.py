#!/usr/bin/env python3
"""Collect the P4 Unity Editor preflight: copy the images and preflight-p4.json, decode every card with the unchanged VLP3 decoder
(experiments/VRCClientValidationP3/card_p3.py) and compare with the values the rig was built for. Writes summary.json and SHA256SUMS.
Editor evidence only (not VRChat client evidence).

Tolerances (fixed before the first P4 preflight run; the P3 ones are reused unchanged):
  every P3 check (collect_preflight_p3.check_live / check_marker), now also for card 26;
  every isolated card image decodes as NOT mirrored (the cards are seen from their front, card 26 from the view position);
  first-person emulation (Head Chop: head bone x 1e-4, 1920 x 1080, 60 deg): card 26 decodes exactly once, not mirrored, and passes
  check_live with the chest frame's view; no head card (20-24) decodes (they shrink with the head).

    python3 experiments/VRCClientValidationP4/collect_preflight_p4.py <unity output folder> <repository results folder>
"""
from __future__ import annotations

import hashlib
import json
import shutil
import sys
from pathlib import Path

P3 = Path(__file__).resolve().parents[1] / "VRCClientValidationP3"
sys.path.insert(0, str(P3))
import card_p3 as card  # noqa: E402
from collect_preflight_p3 import ANGLE_TOLERANCE, AIM_PIXELS, LOG_TOLERANCE, LONG_ARM_FRACTION, check_live, check_marker  # noqa: E402
from test_card_p3 import QuantisationTests  # noqa: E402

HEAD_CARDS = (20, 21, 22, 23, 24)


def check_card_image(image, decoded, expected):
    """One isolated card image (decode_image result) -> list of problems."""
    if not decoded["accepted"]:
        return [decoded.get("reason", "not decoded")]
    problems = ["seen mirrored"] if decoded["mirrored"] else []
    if image["card"] == 29:
        hex_word = card.to_bytes(decoded["bits"]).hex()
        return problems + ([] if hex_word == QuantisationTests.REFERENCE_HEX else [f"golden {hex_word} != {QuantisationTests.REFERENCE_HEX}"])
    return problems + check_live(decoded["payload"], image, expected)


def check_first_person(view, found, expected):
    """First-person emulation (decode_all results) -> list of problems."""
    mine = [r for r in found if r["payload"]["card_id"] == 26]
    if len(mine) != 1:
        return [f"card 26 decoded {len(mine)} times"]
    problems = ["card 26 seen mirrored"] if mine[0]["mirrored"] else []
    problems += check_live(mine[0]["payload"], view, expected)
    head = sorted(r["payload"]["card_id"] for r in found if r["payload"]["card_id"] in HEAD_CARDS)
    if head:
        problems.append(f"head cards decoded although the head is shrunk: {head}")
    return problems


def main() -> int:
    source, target = Path(sys.argv[1]), Path(sys.argv[2])
    preflight = json.loads((source / "preflight-p4.json").read_text(encoding="utf-8-sig"))
    target.mkdir(parents=True, exist_ok=False)
    rows, failures = [], 0
    for image in preflight["images"]:
        shutil.copy2(source / image["file"], target / image["file"])
        result = card.decode_image(card.read_png(source / image["file"]))
        row = {"file": image["file"], "card": image["card"], "avatar_scale": image["avatar_scale"], "px_per_cell": image["px_per_cell"],
               "roll_deg": image["roll_deg"], "accepted": result["accepted"], "mirrored": result.get("mirrored"),
               "measured_px_per_cell": round(result.get("px_per_cell", 0), 2), "problems": check_card_image(image, result, preflight["expected"])}
        if result["accepted"] and image["card"] != 29:
            payload = result["payload"]
            row["decoded"] = {k: payload[k] for k in ("col_x", "col_y", "col_z", "normal_len", "tangent_len", "world_scale", "s1_ratio", "yaw", "pitch", "status")}
            row["expected_view"] = image["head_proxy_view"]
        failures += bool(row["problems"])
        rows.append(row)
        print(("FAIL " if row["problems"] else "PASS ") + image["file"], row["problems"])
    first_person = preflight.get("first_person", [])
    for view in first_person:
        shutil.copy2(source / view["file"], target / view["file"])
        found = card.decode_all(card.read_png(source / view["file"]))
        view["decoded_cards"] = sorted([r["payload"]["card_id"], r["mirrored"], round(r["px_per_cell"], 2)] for r in found)
        view["problems"] = check_first_person(view, found, preflight["expected"])
        failures += bool(view["problems"])
        print(("FAIL " if view["problems"] else "PASS ") + view["file"], view["problems"], view["decoded_cards"])
    markers = preflight.get("markers", [])
    for marker in markers:
        shutil.copy2(source / marker["file"], target / marker["file"])
        marker["problems"] = check_marker(card.read_png(source / marker["file"]), marker)
        failures += bool(marker["problems"])
        print(("FAIL " if marker["problems"] else "PASS ") + marker["file"], marker["problems"], marker.get("offset_px"))
    for extra in ("preflight-p4.json", "p4-avatar-preview.png", "../client-p4-inputs.json", "../material-contacts-sdk.json"):   # inputs: overlay SHA-256 and commit
        if (source / extra).exists():
            shutil.copy2(source / extra, target / Path(extra).name)
    total = len(rows) + len(first_person) + len(markers)
    summary = {"evidence": "Unity Editor preflight (not VRChat client evidence)", "unity": preflight.get("unity"), "gpu": preflight.get("gpu"),
               "tolerances": {"log": LOG_TOLERANCE, "angle_deg": ANGLE_TOLERANCE, "long_arm_fraction": LONG_ARM_FRACTION, "aim_px": AIM_PIXELS,
                              "isolated_cards_not_mirrored": True, "first_person": "card 26 once, not mirrored, check_live; no head card"},
               "images": rows, "first_person": first_person, "markers": markers, "failed": failures,
               "player_assetbundle_built": preflight.get("unity_player_assetbundle_built"),
               "material_contacts": preflight.get("material_contacts_receiver"),
               "pass": failures == 0 and bool(rows) and len(first_person) > 0 and bool(preflight.get("unity_player_assetbundle_built"))}
    (target / "summary.json").write_text(json.dumps(summary, indent=2) + "\n")
    # Paths relative to the experiment root (results/<run>/<file>), as scripts/run_license_free_checks.py verifies them.
    lines = [f"{hashlib.sha256(p.read_bytes()).hexdigest()}  results/{target.name}/{p.name}" for p in sorted(target.iterdir()) if p.name != "SHA256SUMS"]
    (target / "SHA256SUMS").write_text("\n".join(lines) + "\n")
    print("PASS" if summary["pass"] else "FAIL", f"{total - failures}/{total}")
    return 0 if summary["pass"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
