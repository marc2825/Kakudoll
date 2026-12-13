#!/usr/bin/env python3
"""Judge the five P4 captures against the frozen CRITERIA.md (thresholds below are the same numbers; change neither after capturing).

    python3 experiments/VRCClientValidationP4/judge_captures_p4.py --capture1 c1.decoded.json --capture2 c2.decoded.json \
        --capture3 c3.decoded.json --capture4 c4.decoded.json --capture5a c5a.decoded.json --capture5b c5b.decoded.json \
        --attestation attestation.json --out verdicts.json

Captures (CAPTURE_PROCEDURE.md): 1 Desktop mirror looking level, 2 the same place looking down in the mirror, 3 first person looking
down at the chest card 26, 4 handheld camera photo, 5 SteamVR mirror view (5a looking down at card 26, 5b the mirror; judged together). Inputs are the JSON files written by the unchanged P3 decoder
(experiments/VRCClientValidationP3/decode_card_p3.py) and the operator's attestation (template: attestation-template.json).
A missing input makes the items that need it UNASSESSED; nothing is ever reported as PASS without its evidence.

P1 differs from P3: P3 compared the head and chest cards' pitch in ONE capture, but the two frames sit at different heights, so the
mirror camera's elevation differs by about 9 deg even when the head is not tilted (head bone 1.67 m, chest 1.40 m, eye 1.73 m, mirror
camera about 2 m away). P4 compares the CHANGE of both pitches between captures 1 and 2: that cancels the fixed geometry, and the
camera's own movement between the captures adds less than 1 deg to the difference (the eye moves a few cm, about 2 m away).
"""
from __future__ import annotations

import argparse
import json
import math
from pathlib import Path

RATIO = 0.01            # P2, H1/H2, MC-2: ratios within 1 %
SCALE_MIN = 0.05        # capture 1 must be taken at an avatar scale at least 5 % away from 1
P1_PASS_DEG = 5.0       # head frame turned at least 5 deg more than the chest frame between captures 1 and 2
P1_FAIL_DEG = 2.0       # at most 2 deg although the operator saw the head tilt in the mirror
SAME_PLACE = 0.25       # captures 1 and 2: mirror-camera-to-screen-camera distance within 25 % (the operator did not walk)
SAME_POINT_M = 0.001    # "the same position" (draw position vs VRChat's camera position)
IPD_RANGE = (0.045, 0.080)
HALF_IPD_TOLERANCE = 0.005
HEAD_CARDS = (20, 21, 22, 23, 24)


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
    return value is not None and bool(want) and value > 0 and abs(math.log(value / want)) <= math.log(1 + tolerance)


def merge(*captures):
    """Several decoded captures judged as one (capture 5a + 5b)."""
    present = [c for c in captures if c]
    return {"cards": [card for c in present for card in c["cards"]]} if present else None


def verdict(result, why, **values):
    # Not "status": card 24's values include the decoded status byte (the first client trial crashed here).
    return {"verdict": result, "why": why, **values}


def tile_colour(value):
    if isinstance(value, str):
        colour = value.strip().lower()
        if colour in ("cyan", "magenta"):
            return colour
    return None


def judge_visual(out, attestation):
    visual = attestation.get("visual") or {}
    negative = tile_colour(visual.get("negative_tile_colour"))
    for item, key, good in (("S1_long_arm", "long_arm_centred", True), ("aiming_rings", "aiming_rings_concentric", True),
                            ("negative_tile", "negative_tile_colour", "magenta"), ("proof_texture", "proof_texture_seen", True)):
        value = negative if item == "negative_tile" else visual.get(key)
        if item != "negative_tile" and negative == "cyan":
            out[item] = verdict("UNASSESSED", "cyan negative control invalidates visual observations", attested=value)
        else:
            valid = isinstance(value, type(good))
            result = ("PASS" if value == good else "FAIL") if valid else "UNASSESSED"
            out[item] = verdict(result, "operator attestation (visual)", attested=value)
    # Completeness records answers, including negative ones. A partial visual object must not pass this check.
    header = (attestation.get(k) for k in ("operator", "date", "client_build"))
    checks = ("long_arm_centred", "aiming_rings_concentric", "blink_seen", "proof_texture_seen")
    out["attestation_complete"] = (
        all(isinstance(v, str) and v.strip() for v in header)
        and isinstance((attestation.get("capture2") or {}).get("head_tilt_visible_in_mirror"), bool)
        and all(isinstance(visual.get(k), bool) for k in checks)
        and tile_colour(visual.get("s1_tile_colour")) is not None and negative is not None)


def judge_p1(c1, c2, attestation):
    head1, chest1, head2, chest2 = first(c1, 20, True), first(c1, 25, True), first(c2, 20, True), first(c2, 25, True)
    if not (head1 and chest1 and head2 and chest2):
        return verdict("UNASSESSED", "needs cards 20 and 25 in the mirror of both capture 1 (level) and capture 2 (looking down)")
    if not near(head2["world_scale"], head1["world_scale"]):
        return verdict("UNASSESSED", "captures 1 and 2 were taken at different avatar scales",
                       world_scale=[head1["world_scale"], head2["world_scale"]])
    d1, d2 = head1["d_screen"], head2["d_screen"]
    if not (d1 and d2) or abs(math.log(d2 / d1)) > math.log(1 + SAME_PLACE):
        return verdict("UNASSESSED", "the operator moved between captures 1 and 2 (mirror camera distance changed more than 25 %)", d_screen=[d1, d2])
    head_change, chest_change = head2["pitch"] - head1["pitch"], chest2["pitch"] - chest1["pitch"]
    relative = head_change - chest_change
    values = dict(relative_deg=relative, head_change_deg=head_change, chest_change_deg=chest_change, d_screen=[d1, d2])
    if relative >= P1_PASS_DEG:
        return verdict("PASS", "the head card's frame turned with the head (rootBone), relative to the chest card's frame", **values)
    if relative <= -P1_PASS_DEG:
        return verdict("FAIL", "the head card's frame turned the opposite way to a downward head tilt", **values)
    tilt_seen = (attestation or {}).get("capture2", {}).get("head_tilt_visible_in_mirror")
    if abs(relative) <= P1_FAIL_DEG and tilt_seen is True:
        return verdict("FAIL", "the head tilted visibly in the mirror, but the head and chest frames turned by the same angle", **values)
    return verdict("UNASSESSED", "relative turn between the thresholds, or no attested visible head tilt", head_tilt_visible_in_mirror=tilt_seen, **values)


def judge(c1, c2, c3, c4, c5, attestation):
    out = {}
    head = first(c1, 20, True)              # head-rigid card seen in the mirror (capture 1)
    scale = head["world_scale"] if head else None
    scale_ok = scale is not None and scale > 0 and abs(math.log(scale)) > math.log(1 + SCALE_MIN)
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
    out["P1"] = judge_p1(c1, c2, attestation)
    if head:
        ok = head["mirror_mode"] == 2 and head["camera_mode"] == 0 and head["view_valid"] == 1 and head["d_mirror"] <= SAME_POINT_M
        out["view_desktop_mirror"] = verdict("PASS" if ok else "FAIL", "desktop mirror pass: mode 2, effect on, draw position = mirror camera position",
                                             mirror_mode=head["mirror_mode"], camera_mode=head["camera_mode"], d_mirror=head["d_mirror"])
    else:
        out["view_desktop_mirror"] = verdict("UNASSESSED", "card 20 not decoded in the mirror of capture 1")
    # Capture 3: first person, the chest card 26 seen directly (Head Chop shrinks the head for this view).
    direct = cards(c3, 26, False)
    if direct:
        f, seen = direct[0]["fields"], len([c for c in c3["cards"] if c["card_id"] in HEAD_CARDS and not c["mirrored"]])
        ok = f["mirror_mode"] == 0 and f["camera_mode"] == 0 and f["view_valid"] == 1 and f["d_screen"] <= SAME_POINT_M
        out["view_normal_pass_and_head_chop"] = verdict("PASS" if ok else "FAIL", "normal pass (first person, Head Chop active): chest card 26 decodes, effect on, draw position = screen camera",
                                                        mirror_mode=f["mirror_mode"], camera_mode=f["camera_mode"], d_screen=f["d_screen"],
                                                        px_per_cell=direct[0].get("px_per_cell"), head_cards_seen_directly=seen)
        ws = f["world_scale"]
        if ws and abs(math.log(ws)) > math.log(1 + SCALE_MIN):
            if near(f["normal_len"] / ws, 1):
                out["P2_first_person"] = verdict("PASS", "|normalOS| = world scale in the normal pass (card 26)", ratio=f["normal_len"] / ws)
            elif near(f["normal_len"], 1):
                out["P2_first_person"] = verdict("FAIL", "|normalOS| = 1 in the normal pass although the world scale is not 1", ratio=f["normal_len"] / ws)
            else:
                out["P2_first_person"] = verdict("UNASSESSED", "neither pattern", ratio=f["normal_len"] / ws)
        else:
            out["P2_first_person"] = verdict("UNASSESSED", "capture 3 at avatar scale 1 (or world scale not decoded)", world_scale=ws)
    else:
        out["view_normal_pass_and_head_chop"] = verdict("UNASSESSED", "chest card 26 not decoded directly in capture 3")
        out["P2_first_person"] = verdict("UNASSESSED", "needs card 26 in capture 3")
    mc = first(c1, 24, True)
    receiver = (attestation or {}).get("capture1", {}).get("material_contacts_receiver")
    if mc and receiver is not True:
        out["MC-1"] = verdict("UNASSESSED", "card 24 decoded, but no Material Contacts receiver is attested (SDK 3.10.6+)", status=mc["status"])
        out["MC-2"] = verdict("UNASSESSED", "needs MC-1")
    elif mc:
        delivered = bool(mc["status"] & (1 << 6)) and bool(mc["status"] & (1 << 1))
        out["MC-1"] = verdict("PASS" if delivered else "FAIL", "Material Contacts matrix reaches the shader (mirror pass)", status=mc["status"])
        if not delivered or not scale_ok:
            out["MC-2"] = verdict("UNASSESSED", "needs MC-1 and capture 1 at a measured avatar scale away from 1")
        else:
            columns = [mc.get(k) for k in ("col_x", "col_y", "col_z")]
            col = math.prod(columns) ** (1 / 3) if all(c is not None and c > 0 for c in columns) else None
            out["MC-2"] = (verdict("PASS", "matrix includes the avatar scale", answer="scaled", col=col) if near(col, scale) else
                           verdict("PASS", "matrix has no scale", answer="unscaled", col=col) if near(col, 1) else
                           verdict("UNASSESSED", "column length neither 1 nor the scale", col=col))
    else:
        out["MC-1"] = verdict("UNASSESSED", "card 24 not decoded (needs the Material Contacts receiver, SDK 3.10.6+)")
        out["MC-2"] = verdict("UNASSESSED", "needs MC-1")
    out["MC-3"] = verdict("UNASSESSED", "lag needs a fast head turn (optional video); not decided from still captures")
    out["MC-4"] = verdict("UNASSESSED", "needs a second client (optional)")
    # Capture 4: only cards the photo camera sees DIRECTLY. A card seen in a mirror inside the photo is drawn by the mirror's camera,
    # which sits behind the mirror, so its distance to the photo camera is never 0 (changed 2026-12-04 before any capture 4).
    photo = [c["fields"] for c in (c4 or {}).get("cards", []) if not c["mirrored"]]
    in_mirror = [c["fields"] for c in (c4 or {}).get("cards", []) if c["mirrored"]]
    mirror_modes = [(f["mirror_mode"], f["camera_mode"]) for f in in_mirror]
    if photo:
        ok = all(f["camera_mode"] in (1, 2) and f["view_valid"] == 1 and f["d_photo"] <= SAME_POINT_M for f in photo)
        out["view_handheld_camera"] = verdict("PASS" if ok else "FAIL", "handheld camera: camera mode 1/2, effect on, draw position = photo camera",
                                              modes=[(f["mirror_mode"], f["camera_mode"]) for f in photo], d_photo=[f["d_photo"] for f in photo],
                                              mirrored_cards_not_used=mirror_modes)
    else:
        out["view_handheld_camera"] = verdict("UNASSESSED", "no card decoded directly in capture 4 (point the camera at the avatar, not at a mirror)",
                                              mirrored_cards_not_used=mirror_modes)
    # P5 rule for the same question (frozen 2026-12-04 AFTER the first capture 4; CRITERIA.md "P5"). The P4 item above is kept unchanged.
    # A direct card is one the shader says was not drawn in a mirror pass (mirror mode 0): VRChat's saved photo can be flipped left-right,
    # so the image's handedness does not say whether a card was seen in a mirror. Card 24 is left out: its effect needs a Material Contacts
    # receiver, not a camera.
    all_cards = [(c["card_id"], c["fields"]) for c in (c4 or {}).get("cards", [])]
    direct = [(i, f) for i, f in all_cards if f["mirror_mode"] == 0 and i != 24]
    if direct:
        ok = all(f["camera_mode"] in (1, 2) and f["view_valid"] == 1 and f["d_photo"] <= SAME_POINT_M for _, f in direct)
        out["view_handheld_camera_p5"] = verdict(
            "PASS" if ok else "FAIL", "P5: cards drawn outside a mirror pass (shader mirror mode 0), card 24 excluded: camera mode 1/2, effect on, "
            "draw position = photo camera", cards=[i for i, _ in direct], camera_modes=[f["camera_mode"] for _, f in direct],
            view_valid=[f["view_valid"] for _, f in direct], d_photo=[f["d_photo"] for _, f in direct],
            image_mirrored=[c["mirrored"] for c in c4["cards"] if c["fields"]["mirror_mode"] == 0 and c["card_id"] != 24])
    else:
        out["view_handheld_camera_p5"] = verdict("UNASSESSED", "P5: no card drawn outside a mirror pass in capture 4 (card 24 excluded)",
                                                 mirror_pass_cards=[i for i, f in all_cards if f["mirror_mode"] != 0])
    vr_direct = [c["fields"] for c in (c5 or {}).get("cards", []) if not c["mirrored"]]
    vr_mirror = [c["fields"] for c in (c5 or {}).get("cards", []) if c["mirrored"]]
    ipd = next((f["ipd"] for f in vr_direct if f["stereo"] == 1 and (f.get("ipd") or 0) > 0), None)
    if ipd is not None:
        out["VR_stereo"] = verdict("PASS" if IPD_RANGE[0] <= ipd <= IPD_RANGE[1] else "FAIL", "stereo arrays reach the shader; IPD plausible", ipd=ipd)
    else:
        out["VR_stereo"] = verdict("UNASSESSED", "no stereo card decoded directly in capture 5")
    if vr_mirror:
        f = vr_mirror[0]
        distance = f.get("d_mirror")
        if f["mirror_mode"] != 1 or f["camera_mode"] != 0:
            result = "FAIL"
        elif ipd is None or distance is None:
            result = "UNASSESSED"
        else:
            result = "PASS" if ipd / 2 - HALF_IPD_TOLERANCE <= distance <= ipd / 2 + HALF_IPD_TOLERANCE else "FAIL"
        out["view_VR_mirror"] = verdict(result, "VR mirror: mode 1; the eye is half an IPD from VRChat's mirror centre",
                                        mirror_mode=f["mirror_mode"], d_mirror=distance, ipd=ipd)
    else:
        out["view_VR_mirror"] = verdict("UNASSESSED", "no mirrored card decoded in capture 5")
    judge_visual(out, attestation or {})
    return out


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    for name in ("capture1", "capture2", "capture3", "capture4", "capture5a", "capture5b", "attestation"):
        p.add_argument("--" + name, type=Path)
    p.add_argument("--out", type=Path, required=True)
    a = p.parse_args()
    verdicts = judge(load(a.capture1), load(a.capture2), load(a.capture3), load(a.capture4), merge(load(a.capture5a), load(a.capture5b)),
                     load(a.attestation))
    a.out.write_text(json.dumps(verdicts, indent=2) + "\n")
    for k, v in verdicts.items():
        print(k, v if isinstance(v, bool) else v["verdict"])
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
