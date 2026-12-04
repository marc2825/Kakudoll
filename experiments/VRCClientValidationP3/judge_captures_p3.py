#!/usr/bin/env python3
"""Judge the three P3 captures against the frozen CRITERIA.md (thresholds below are the same numbers; change neither after capturing).

    python3 experiments/VRCClientValidationP3/judge_captures_p3.py --capture1 c1.decoded.json --capture1b c1b.decoded.json \
        --capture2 c2.decoded.json --capture3 c3.decoded.json --attestation attestation.json --out verdicts.json

Capture 1b (added 2026-12-04, before any procedure capture): the same place and scale as capture 1, looking down about 50 deg so that
the chest card 25 is seen directly (at 30 deg it is below the frame with the default 60 deg field of view).

Inputs are the JSON files written by decode_card_p3.py and the operator's attestation (template: attestation-template.json).
A missing input makes the items that need it UNASSESSED; nothing is ever reported as PASS without its evidence.
"""
from __future__ import annotations

import argparse
import json
import math
from pathlib import Path

RATIO = 0.01            # P2, H1/H2, MC-2: ratios within 1 %
SCALE_MIN = 0.05        # capture 1 must be taken at an avatar scale at least 5 % away from 1
P1_MIN_DEG = 10.0       # head vs chest card pitch difference when the operator looked down about 30 deg
P1_FAIL_DEG = 2.0
SAME_POINT_M = 0.001    # "the same position" (draw position vs VRChat's camera position)
IPD_RANGE = (0.045, 0.080)
HALF_IPD_TOLERANCE = 0.005


def load(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig")) if path else None


def cards(capture, card_id, mirrored=None):
    if not capture:
        return []
    return [c for c in capture["cards"] if c["card_id"] == card_id and (mirrored is None or c["mirrored"] == mirrored)]


def first(capture, card_id, mirrored=None):
    found = cards(capture, card_id, mirrored)
    return found[0]["fields"] if found else None


def near(value, want, tolerance=RATIO):
    return value is not None and want and abs(math.log(value / want)) <= math.log(1 + tolerance)


def verdict(result, why, **values):
    # Not "status": card 24's values include the decoded status byte (the first client trial crashed here).
    return {"verdict": result, "why": why, **values}


def judge(c1, c2, c3, attestation, c1b=None):
    out = {}
    head = first(c1, 20, True)              # head-rigid card seen in the mirror (capture 1)
    chest = first(c1, 25, False) or first(c1, 25, True)
    scale = head["world_scale"] if head else None
    scale_ok = scale is not None and abs(math.log(scale)) > math.log(1 + SCALE_MIN)
    out["capture1_scale"] = verdict("PASS" if scale_ok else "UNASSESSED", "measured world scale of card 20 (rest edge vs skinned edge)", world_scale=scale)
    x100 = first(c1, 22, True)
    if head and x100 and scale_ok:
        r20, r22 = head["normal_len"] / scale, x100["normal_len"] / (100 * scale)
        if near(r20, 1) and near(r22, 1):
            out["P2"] = verdict("PASS", "|normalOS| = world scale (card 20) and 100 x world scale (card 22)", ratio20=r20, ratio22=r22)
        elif near(head["normal_len"], 1) and near(x100["normal_len"], 100):
            out["P2"] = verdict("FAIL", "|normalOS| does not follow the avatar scale (normals normalised or scale elsewhere)", ratio20=r20, ratio22=r22)
        else:
            out["P2"] = verdict("UNASSESSED", "neither pattern", ratio20=r20, ratio22=r22)
    else:
        out["P2"] = verdict("UNASSESSED", "needs cards 20 and 22 in the mirror of capture 1 at avatar scale != 1")
    h2 = first(c1, 21, True)
    if head and h2 and scale_ok:
        c20 = (head["col_x"] * head["col_y"] * head["col_z"]) ** (1 / 3)
        c21 = (h2["col_x"] * h2["col_y"] * h2["col_z"]) ** (1 / 3)
        if near(c20, 1) and near(c21, 1):
            out["H1_H2"] = verdict("PASS", "H1: model matrix = TRS(rootBone, 1)", answer="H1", col20=c20, col21=c21)
        elif near(c20, scale) and near(c21, 2 * scale):
            out["H1_H2"] = verdict("PASS", "H2: model matrix carries the lossy scale", answer="H2", col20=c20, col21=c21)
        else:
            out["H1_H2"] = verdict("UNASSESSED", "neither H1 nor H2", col20=c20, col21=c21)
    else:
        out["H1_H2"] = verdict("UNASSESSED", "needs cards 20 and 21 in the mirror of capture 1 at avatar scale != 1")
    looked_down = (attestation or {}).get("capture1", {}).get("looked_down_deg")
    if head and chest and looked_down is not None:
        diff = abs(head["pitch"] - chest["pitch"])
        if diff >= P1_MIN_DEG:
            out["P1"] = verdict("PASS", "the head card's frame rotates with the head (rootBone), not with the body", pitch_difference=diff)
        elif diff <= P1_FAIL_DEG and looked_down >= 20:
            out["P1"] = verdict("FAIL", "head and chest cards see the same pitch although the head was tilted", pitch_difference=diff)
        else:
            out["P1"] = verdict("UNASSESSED", "pitch difference between thresholds", pitch_difference=diff)
    else:
        out["P1"] = verdict("UNASSESSED", "needs cards 20 and 25 in capture 1 and the attested head tilt")
    if head:
        ok = head["mirror_mode"] == 2 and head["camera_mode"] == 0 and head["view_valid"] == 1 and head["d_mirror"] <= SAME_POINT_M
        out["view_desktop_mirror"] = verdict("PASS" if ok else "FAIL", "desktop mirror pass: mode 2, effect on, draw position = mirror camera position",
                                             mirror_mode=head["mirror_mode"], camera_mode=head["camera_mode"], d_mirror=head["d_mirror"])
    else:
        out["view_desktop_mirror"] = verdict("UNASSESSED", "card 20 not decoded in the mirror of capture 1")
    # Card 25 seen directly: capture 1b (looking down about 50 deg); capture 1 only if it happens to show it.
    source = c1b if first(c1b, 25, False) else c1
    direct = first(source, 25, False)
    if direct:
        ok = direct["mirror_mode"] == 0 and direct["camera_mode"] == 0 and direct["view_valid"] == 1 and direct["d_screen"] <= SAME_POINT_M
        out["view_normal_pass_and_head_chop"] = verdict("PASS" if ok else "FAIL", "normal pass (first person, Head Chop active): chest card decodes, effect on, draw position = screen camera",
                                                        d_screen=direct["d_screen"], head_cards_seen_directly=len([c for c in (source or {}).get("cards", []) if c["card_id"] in (20, 21, 22, 23) and not c["mirrored"]]),
                                                        capture="1b" if source is c1b else "1")
    else:
        out["view_normal_pass_and_head_chop"] = verdict("UNASSESSED", "chest card 25 not decoded directly in capture 1b (or 1)")
    mc = first(c1, 24, True)
    receiver = (attestation or {}).get("capture1", {}).get("material_contacts_receiver")
    if mc and receiver is not True:
        out["MC-1"] = verdict("UNASSESSED", "card 24 decoded, but no Material Contacts receiver is attested (SDK 3.10.6+)", status=mc["status"])
        out["MC-2"] = verdict("UNASSESSED", "needs MC-1")
    elif mc:
        delivered = bool(mc["status"] & (1 << 6)) and bool(mc["status"] & (1 << 1))
        out["MC-1"] = verdict("PASS" if delivered else "FAIL", "Material Contacts matrix reaches the shader (mirror pass)", status=mc["status"])
        col = (mc["col_x"] * mc["col_y"] * mc["col_z"]) ** (1 / 3) if delivered and mc["col_x"] else None
        out["MC-2"] = (verdict("PASS", "matrix includes the avatar scale", answer="scaled", col=col) if near(col, scale) else
                       verdict("PASS", "matrix has no scale", answer="unscaled", col=col) if near(col, 1) else
                       verdict("UNASSESSED", "column length neither 1 nor the scale", col=col))
    else:
        out["MC-1"] = verdict("UNASSESSED", "card 24 not decoded (needs the Material Contacts receiver, SDK 3.10.6+)")
        out["MC-2"] = verdict("UNASSESSED", "needs MC-1")
    out["MC-3"] = verdict("UNASSESSED", "lag needs a fast head turn (optional video); not decided from still captures")
    out["MC-4"] = verdict("UNASSESSED", "needs a second client (optional)")
    photo = [c["fields"] for c in (c2 or {}).get("cards", [])]
    if photo:
        ok = all(f["camera_mode"] in (1, 2) and f["view_valid"] == 1 and f["d_photo"] <= SAME_POINT_M for f in photo)
        out["view_handheld_camera"] = verdict("PASS" if ok else "FAIL", "handheld camera: camera mode 1/2, effect on, draw position = photo camera",
                                              modes=[(f["mirror_mode"], f["camera_mode"]) for f in photo], d_photo=[f["d_photo"] for f in photo])
    else:
        out["view_handheld_camera"] = verdict("UNASSESSED", "no card decoded in capture 2")
    vr_direct = [c["fields"] for c in (c3 or {}).get("cards", []) if not c["mirrored"]]
    vr_mirror = [c["fields"] for c in (c3 or {}).get("cards", []) if c["mirrored"]]
    ipd = next((f["ipd"] for f in vr_direct if f["stereo"] == 1 and f["ipd"] > 0), None)
    if ipd is not None:
        out["VR_stereo"] = verdict("PASS" if IPD_RANGE[0] <= ipd <= IPD_RANGE[1] else "FAIL", "stereo arrays reach the shader; IPD plausible", ipd=ipd)
    else:
        out["VR_stereo"] = verdict("UNASSESSED", "no stereo card decoded directly in capture 3")
    if vr_mirror:
        f = vr_mirror[0]
        ok = f["mirror_mode"] == 1 and f["camera_mode"] == 0 and (ipd is None or abs(f["d_mirror"] - ipd / 2) <= HALF_IPD_TOLERANCE)
        out["view_VR_mirror"] = verdict("PASS" if ok else "FAIL", "VR mirror: mode 1; the eye is half an IPD from VRChat's mirror centre",
                                        mirror_mode=f["mirror_mode"], d_mirror=f["d_mirror"], ipd=ipd)
    else:
        out["view_VR_mirror"] = verdict("UNASSESSED", "no mirrored card decoded in capture 3")
    visual = (attestation or {}).get("visual", {})
    for item, key, good in (("S1_long_arm", "long_arm_centred", True), ("aiming_rings", "aiming_rings_concentric", True),
                            ("negative_tile", "negative_tile_colour", "magenta"), ("proof_texture", "proof_texture_seen", True)):
        value = visual.get(key)
        out[item] = verdict("UNASSESSED" if value is None else ("PASS" if value == good else "FAIL"), "operator attestation (visual)", attested=value)
    out["attestation_complete"] = bool(attestation) and all((attestation or {}).get(k) for k in ("operator", "date", "client_build"))
    return out


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    for name in ("capture1", "capture1b", "capture2", "capture3", "attestation"):
        p.add_argument("--" + name, type=Path)
    p.add_argument("--out", type=Path, required=True)
    a = p.parse_args()
    verdicts = judge(load(a.capture1), load(a.capture2), load(a.capture3), load(a.attestation), load(a.capture1b))
    a.out.write_text(json.dumps(verdicts, indent=2) + "\n")
    for k, v in verdicts.items():
        print(k, v if isinstance(v, bool) else v["verdict"])
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
