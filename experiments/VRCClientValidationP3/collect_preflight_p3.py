#!/usr/bin/env python3
"""Collect the P3 Unity Editor preflight: copy the images and preflight-p3.json, decode every card with card_p3 and compare with
the values the rig was built for. Writes summary.json and SHA256SUMS. Editor evidence only (not VRChat client evidence).

Tolerances (fixed before the first preflight run):
  golden card 29: the 34 decoded bytes equal test_card_p3.QuantisationTests.REFERENCE_HEX exactly (shader encoder == Python spec);
  log fields (column lengths, |normalOS|, world scale, S1 ratio): |ln(decoded / expected)| <= 0.005 (step 0.27 % plus float);
  yaw / pitch: within 0.2 deg of the camera direction in the card's rootBone frame (steps 0.088 / 0.044 deg);
  Editor has no VRChat globals: mirror / camera / face modes 0, distances 0, eye index 2; status = matrix present + view valid.

    python3 experiments/VRCClientValidationP3/collect_preflight_p3.py <unity output folder> <repository results folder>
"""
from __future__ import annotations

import hashlib
import json
import math
import shutil
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import card_p3 as card  # noqa: E402
from test_card_p3 import QuantisationTests  # noqa: E402

LOG_TOLERANCE = 0.005
ANGLE_TOLERANCE = 0.2
LONG_ARM_FRACTION = 0.1    # sphere centre within 10 % of the target ring's radius of the ring centre
AIM_PIXELS = 2.0           # aiming rings centred on the projected head origin within 2 px (256 x 256 image)


def check_marker(image, marker):
    """Visual markers, measured on the Editor image (the same reading the operator does by eye in the client)."""
    import numpy as np
    r, g, b = image[..., 0], image[..., 1], image[..., 2]
    white = (r > 200) & (g > 200) & (b > 200)
    ys, xs = np.nonzero(white)
    if len(xs) < 30:
        return [f"{marker['file']}: ring not visible"]
    centre = np.array([xs.mean(), ys.mean()]) + 0.5
    if marker["kind"] == "long_arm":
        my, mx = np.nonzero((r > 200) & (g < 80) & (b > 200))
        if len(mx) < 5:
            return [f"{marker['file']}: sphere not visible"]
        radius = np.mean(np.hypot(xs + 0.5 - centre[0], ys + 0.5 - centre[1]))
        offset = float(np.hypot(mx.mean() + 0.5 - centre[0], my.mean() + 0.5 - centre[1]))
        marker["offset_px"], marker["ring_radius_px"] = round(offset, 2), round(float(radius), 2)
        return [] if offset <= LONG_ARM_FRACTION * radius else [f"{marker['file']}: sphere {offset:.1f} px from the ring centre (radius {radius:.1f})"]
    offset = float(np.hypot(*(centre - np.array(marker["head_px"]))))
    marker["offset_px"] = round(offset, 2)
    return [] if offset <= AIM_PIXELS else [f"{marker['file']}: rings centred {offset:.1f} px from the head origin"]


def check_live(payload, image, expected):
    problems = []
    scale = image["avatar_scale"]
    card_info = expected["card" + str(image["card"])]

    def log_close(name, want):
        got = payload[name]
        if got is None or abs(math.log(got / want)) > LOG_TOLERANCE:
            problems.append(f"{name} {got} != {want}")

    if payload["card_id"] != image["card"]:
        problems.append(f"card_id {payload['card_id']}")
    for name in ("col_x", "col_y", "col_z"):
        log_close(name, card_info["column_length_H1"])            # Unity: model matrix = TRS(rootBone, 1) (H1, measured in E2)
    log_close("normal_len", card_info["normal_length_per_avatar_scale"] * scale)
    log_close("world_scale", card_info["world_scale_per_avatar_scale"] * scale)
    log_close("s1_ratio", card_info["s1_ratio"])
    yaw, pitch = image["head_proxy_view"]
    if abs((payload["yaw"] - yaw + 180) % 360 - 180) > ANGLE_TOLERANCE:
        problems.append(f"yaw {payload['yaw']} != {yaw}")
    if abs(payload["pitch"] - pitch) > ANGLE_TOLERANCE:
        problems.append(f"pitch {payload['pitch']} != {pitch}")
    for name in ("mirror_mode", "camera_mode", "face_mirror", "stereo"):
        if payload[name] != 0:
            problems.append(f"{name} {payload[name]}")
    if payload["eye_index"] != 2:
        problems.append(f"eye_index {payload['eye_index']}")
    for name in ("d_mirror", "d_screen", "d_photo", "d_mid_screen", "ipd"):
        if payload[name] != 0:
            problems.append(f"{name} {payload[name]}")
    want_status = (1 << card.STATUS_BITS["matrix_present"]) | (1 << card.STATUS_BITS["view_valid"])
    if payload["status"] != want_status or payload["view_valid"] != 1:
        problems.append(f"status {payload['status']:08b} view_valid {payload['view_valid']}")
    return problems


def main() -> int:
    source, target = Path(sys.argv[1]), Path(sys.argv[2])
    preflight = json.loads((source / "preflight-p3.json").read_text(encoding="utf-8-sig"))
    target.mkdir(parents=True, exist_ok=False)
    rows, failures = [], 0
    for image in preflight["images"]:
        shutil.copy2(source / image["file"], target / image["file"])
        result = card.decode_image(card.read_png(source / image["file"]))
        row = {"file": image["file"], "card": image["card"], "avatar_scale": image["avatar_scale"], "px_per_cell": image["px_per_cell"],
               "roll_deg": image["roll_deg"], "accepted": result["accepted"], "measured_px_per_cell": round(result.get("px_per_cell", 0), 2)}
        if not result["accepted"]:
            row["problems"] = [result.get("reason", "not decoded")]
        elif image["card"] == 29:
            hex_word = card.to_bytes(result["bits"]).hex()
            row["golden"] = hex_word
            row["problems"] = [] if hex_word == QuantisationTests.REFERENCE_HEX else [f"golden {hex_word} != {QuantisationTests.REFERENCE_HEX}"]
        else:
            payload = result["payload"]
            row["decoded"] = {k: payload[k] for k in ("col_x", "col_y", "col_z", "normal_len", "tangent_len", "world_scale", "s1_ratio", "yaw", "pitch", "status")}
            row["expected_view"] = image["head_proxy_view"]
            row["problems"] = check_live(payload, image, preflight["expected"])
        failures += bool(row["problems"])
        rows.append(row)
        print(("FAIL " if row["problems"] else "PASS ") + image["file"], row["problems"])
    markers = preflight.get("markers", [])
    for marker in markers:
        shutil.copy2(source / marker["file"], target / marker["file"])
        marker["problems"] = check_marker(card.read_png(source / marker["file"]), marker)
        failures += bool(marker["problems"])
        print(("FAIL " if marker["problems"] else "PASS ") + marker["file"], marker["problems"], marker.get("offset_px"))
    for extra in ("preflight-p3.json", "p3-avatar-preview.png"):
        if (source / extra).exists():
            shutil.copy2(source / extra, target / extra)
    summary = {"evidence": "Unity Editor preflight (not VRChat client evidence)", "unity": preflight.get("unity"), "gpu": preflight.get("gpu"),
               "tolerances": {"log": LOG_TOLERANCE, "angle_deg": ANGLE_TOLERANCE, "long_arm_fraction": LONG_ARM_FRACTION, "aim_px": AIM_PIXELS},
               "images": rows, "markers": markers, "failed": failures,
               "player_assetbundle_built": preflight.get("unity_player_assetbundle_built"),
               "material_contacts": preflight.get("material_contacts_receiver"), "pass": failures == 0 and bool(rows)}
    (target / "summary.json").write_text(json.dumps(summary, indent=2) + "\n")
    # Paths relative to the experiment root (results/<run>/<file>), as scripts/run_license_free_checks.py verifies them.
    lines = [f"{hashlib.sha256(p.read_bytes()).hexdigest()}  results/{target.name}/{p.name}" for p in sorted(target.iterdir()) if p.name != "SHA256SUMS"]
    (target / "SHA256SUMS").write_text("\n".join(lines) + "\n")
    print("PASS" if summary["pass"] else "FAIL", f"{len(rows) + len(markers) - failures}/{len(rows) + len(markers)}")
    return 0 if summary["pass"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
