"""P4 unit tests (NumPy only): card 26 layout (read from the Unity setup code), the P4 judge and the preflight checks.

The card protocol and decoder are P3's (experiments/VRCClientValidationP3, tested there); these tests cover what P4 adds.
"""
from __future__ import annotations

import json
import math
import re
import struct
import sys
import tempfile
import unittest
import zlib
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent / "VRCClientValidationP3"))
import collect_preflight_p4 as collect  # noqa: E402
import fill_attestation_p4 as fill  # noqa: E402
import use_sdk_for_material_contacts as mc_sdk  # noqa: E402
import judge_captures_p4 as judge  # noqa: E402
import measure_tiles_p4 as tiles  # noqa: E402

SETUP = (HERE / "Overlay/Editor/ClientP4Setup.cs").read_text(encoding="utf-8")
BASE = (HERE.parent / "VRCClientValidation/Overlay/Editor/ClientAvatarAssets.cs").read_text(encoding="utf-8")


def vector(pattern, text):
    m = re.search(pattern + r"\s*=?\s*new Vector3\(([^)]*)\)", text)
    assert m, pattern
    return np.array([float(v.strip().rstrip("f")) for v in m.group(1).split(",")])


CARD26 = vector(r"\[26\]", SETUP)
CARD24 = vector(r"\[24\]", SETUP)
TARGET = vector(r"FirstPersonTarget", SETUP)
VIEW = vector(r"descriptor\.ViewPosition", BASE)
HEAD = vector(r"Add\(HumanBodyBones\.Head,human\[HumanBodyBones\.Neck\],", BASE.replace("new Vector3", "=new Vector3"))
CHEST = vector(r"Add\(HumanBodyBones\.Chest,human\[HumanBodyBones\.Spine\],", BASE.replace("new Vector3", "=new Vector3"))
W, H = (float(v.rstrip("f")) for v in re.search(r"CardWidth = ([\d.]+f), CardHeight = ([\d.]+f)", SETUP).groups())
SIZE = float(re.search(r"SizeFactor\(int id\) => id == 26 \? ([\d.]+)f", SETUP).group(1))
CELL = 0.010 * SIZE                               # 10 mm cells at full size
BASE_WALL_Z = float(re.search(r"1\.19f,\.(\d+)f\)", BASE).group(1)) / 100   # the base avatar's diagnostic cards 0 and 1 (z = 0.23)


def look_rotation(forward, up):
    """Unity Quaternion.LookRotation as a matrix (columns = right, up, forward; right = Cross(up, forward))."""
    f = forward / np.linalg.norm(forward)
    r = np.cross(up, f); r /= np.linalg.norm(r)
    return np.column_stack([r, np.cross(f, r), f])


R26 = look_rotation(TARGET - CARD26, np.array([0.0, 0.0, 1.0]))
CORNERS = [CARD26 + R26 @ np.array([sx * W * SIZE / 2, sy * H * SIZE / 2, 0]) for sx in (-1, 1) for sy in (-1, 1)]


def pitched(angle_deg, pivot=True):
    """Eye and view axis when looking down by angle_deg (desktop): the eye turns about the head bone, or stays (pivot=False)."""
    a = math.radians(angle_deg)
    rot = np.array([[1, 0, 0], [0, math.cos(a), -math.sin(a)], [0, math.sin(a), math.cos(a)]])   # Unity Euler(+x): forward goes down
    eye = HEAD + rot @ (VIEW - HEAD) if pivot else VIEW
    return eye, rot @ np.array([0.0, 0.0, 1.0]), rot @ np.array([0.0, 1.0, 0.0])


class Card26LayoutTests(unittest.TestCase):
    def test_faces_the_view_and_reads_unmirrored(self):
        for angle in (0, 70, 75, 80):
            for pivot in (True, False):
                eye = pitched(angle, pivot)[0]
                off = math.degrees(math.acos(np.dot(R26[:, 2], (eye - CARD26) / np.linalg.norm(eye - CARD26))))
                self.assertLess(off, 15, (angle, pivot))
        # Same orientation as the P3 front-view preflight (decoded as not mirrored): uv.x grows to screen right, uv.y to screen up.
        eye = VIEW
        forward = (CARD26 - eye) / np.linalg.norm(CARD26 - eye)
        cam = look_rotation(forward, np.array([0.0, 0.0, 1.0]))
        self.assertLess(np.dot(R26[:, 0], cam[:, 0]), 0)        # card +x -> uv.x decreases (uv = 1 - q.x)
        self.assertGreater(np.dot(R26[:, 1], cam[:, 1]), 0)

    def test_cell_size_on_a_1080p_screen(self):
        for fov in (60, 75):                                    # default vertical view, and a wider setting
            focal = 540 / math.tan(math.radians(fov / 2))
            for angle in (70, 75, 80):                              # the angles of the first-person preflight images
                for pivot in (True, False):
                    eye, axis, up = pitched(angle, pivot)
                    px = focal * CELL / np.linalg.norm(CARD26 - eye)
                    self.assertGreater(px, 4.0, (fov, angle, pivot))       # decoder limit 2.5 px; the P3 trial decoded 2.5-7 px
                    for corner in CORNERS:                                  # the whole card is in the frame
                        d = corner - eye
                        self.assertLess(abs(math.degrees(math.atan2(np.dot(d, up), np.dot(d, axis)))), fov / 2 - 1, (fov, angle, pivot))

    def test_does_not_cover_board_cards_and_is_not_blocked(self):
        self.assertTrue(all(c[2] < CARD24[2] - 0.01 for c in CORNERS))      # behind the board: cannot cover cards 20-25 in the mirror
        # In front of the base avatar's diagnostic cards (the first P4 preflight: a card crossing them was cut in half), so no sight
        # line from the eye (z < 0.23) to card 26 crosses them.
        self.assertTrue(all(c[2] < BASE_WALL_Z - 0.01 for c in CORNERS))
        chest_front = CHEST[2] + 0.16 / 2                                    # base avatar chest box (0.28 x 0.25 x 0.16)
        self.assertTrue(all(c[2] > chest_front + 0.01 for c in CORNERS))
        # Up to 80 deg. Looking straight down (85 deg) the base avatar's eye, 15 cm in front of and 6 cm above the head bone, reaches
        # the top front edge of its own chest box; CAPTURE_PROCEDURE.md asks to stop when card 26 is near the middle of the screen.
        for angle in (60, 70, 75, 80):
            eye = pitched(angle)[0]
            for corner in CORNERS:
                for t in np.linspace(0, 1, 50):
                    p = eye + t * (corner - eye)
                    self.assertLess(p[2], CARD24[2])                         # the sight line stays on this side of the board
                    if abs(p[1] - CHEST[1]) < 0.125 and abs(p[0]) < 0.14:
                        self.assertGreater(p[2], chest_front)                 # and outside the chest box


def entry(card_id, mirrored, **fields):
    base = dict(mirror_mode=2 if mirrored else 0, camera_mode=0, view_valid=1, d_mirror=0.0, d_screen=1.8 if mirrored else 0.0, d_photo=0.0,
                col_x=1.0, col_y=1.0, col_z=1.0, normal_len=1.2, world_scale=1.2, pitch=0.0, status=58, stereo=0, ipd=0.0)
    base.update(fields)
    return {"card_id": card_id, "mirrored": mirrored, "px_per_cell": 7.0, "fields": base}


def mirror_capture(head_pitch, chest_pitch, d_screen=1.8, scale=1.2):
    return {"cards": [entry(20, True, pitch=head_pitch, d_screen=d_screen, normal_len=scale, world_scale=scale),
                      entry(21, True, world_scale=scale), entry(22, True, normal_len=100 * scale, world_scale=scale),
                      entry(25, True, pitch=chest_pitch, d_screen=d_screen, normal_len=scale, world_scale=scale)]}


class JudgeTests(unittest.TestCase):
    def test_no_evidence_is_unassessed(self):
        out = judge.judge(None, None, None, None, None, None)
        self.assertTrue(all(v["verdict"] == "UNASSESSED" for v in out.values() if isinstance(v, dict)))
        self.assertFalse(out["attestation_complete"])

    def test_vr_mirror_needs_ipd_and_checks_half_ipd_with_tolerance(self):
        def mirror(distance, ipd=None, mode=1):
            cards = [entry(20, True, mirror_mode=mode, d_mirror=distance)]
            if ipd is not None:
                cards.append(entry(26, False, stereo=1, ipd=ipd))
            return judge.judge(None, None, None, None, {"cards": cards}, None)["view_VR_mirror"]["verdict"]
        self.assertEqual(mirror(1.2), "UNASSESSED")
        self.assertEqual(mirror(None, 0.064), "UNASSESSED")
        self.assertEqual(mirror(0.032, mode=2), "FAIL")
        for distance in (0.027, 0.032, 0.037):
            self.assertEqual(mirror(distance, 0.064), "PASS")
        for distance in (0.0269, 0.0371):
            self.assertEqual(mirror(distance, 0.064), "FAIL")

    def test_mc2_requires_delivery_and_measured_nonunit_scale(self):
        def measured(scale, length, status=66):
            capture = mirror_capture(0, 0, scale=scale) if scale else {"cards": []}
            capture["cards"].append(entry(24, True, status=status, col_x=length, col_y=length, col_z=length))
            return judge.judge(capture, None, None, None, None, {"capture1": {"material_contacts_receiver": True}})
        for scale in (None, 1.0, 1.01):
            out = measured(scale, 1.0)
            self.assertEqual((out["MC-1"]["verdict"], out["MC-2"]["verdict"]), ("PASS", "UNASSESSED"))
        out = measured(1.2, 1.2, status=64)
        self.assertEqual((out["MC-1"]["verdict"], out["MC-2"]["verdict"]), ("FAIL", "UNASSESSED"))
        for length in (None, 1.15):
            self.assertEqual(measured(1.2, length)["MC-2"]["verdict"], "UNASSESSED")
        for length, answer in ((1.0, "unscaled"), (1.2, "scaled")):
            result = measured(1.2, length)["MC-2"]
            self.assertEqual((result["verdict"], result["answer"]), ("PASS", answer))

    def test_failed_negative_control_invalidates_visual_observations(self):
        visual = dict(negative_tile_colour="Cyan", long_arm_centred=True, aiming_rings_concentric=True, proof_texture_seen=True)
        attested = dict(visual=visual, operator="tester", date="2026-12-13", client_build="test")
        out = judge.judge(None, None, None, None, None, attested)
        self.assertEqual(out["negative_tile"]["verdict"], "FAIL")
        for item in ("S1_long_arm", "aiming_rings", "proof_texture"):
            self.assertEqual(out[item]["verdict"], "UNASSESSED")
        self.assertFalse(out["attestation_complete"])

    def test_recorded_desktop_verdicts_are_unchanged(self):
        folder = HERE / "results" / "2026-12-04-vrchat-desktop-trial-r2"
        captures = [judge.load(folder / (name + ".decoded.json")) for name in ("trial1", "trial2", "trial4", "photo3")]
        actual = judge.judge(*captures, None, judge.load(folder / "attestation.json"))
        self.assertEqual(json.loads(json.dumps(actual)), judge.load(folder / "verdicts-p4.json"))

    def test_p1_uses_the_change_between_captures(self):
        # Untilted geometry: the chest frame sees the mirror camera about 9 deg higher than the head frame in BOTH captures.
        level = mirror_capture(2.0, 11.2)
        down = mirror_capture(17.0, 10.6)                     # head tilted about 15 deg, the eye moved a little
        self.assertEqual(judge.judge(level, down, None, None, None, None)["P1"]["verdict"], "PASS")
        # A single-capture difference would pass this (|0.5 - 11| > 10 deg) although nothing turned between the captures: P4 must not.
        same = mirror_capture(0.5, 11.0)
        out = judge.judge(same, same, None, None, None, None)["P1"]
        self.assertEqual(out["verdict"], "UNASSESSED")
        self.assertAlmostEqual(out["relative_deg"], 0.0)
        tilted = {"capture2": {"head_tilt_visible_in_mirror": True}}
        self.assertEqual(judge.judge(same, same, None, None, None, tilted)["P1"]["verdict"], "FAIL")
        self.assertEqual(judge.judge(level, mirror_capture(-8.0, 11.0), None, None, None, None)["P1"]["verdict"], "FAIL")

    def test_p1_needs_the_same_place_and_scale(self):
        level, down = mirror_capture(2.0, 11.2), mirror_capture(17.0, 10.6, d_screen=1.2)
        self.assertEqual(judge.judge(level, down, None, None, None, None)["P1"]["verdict"], "UNASSESSED")
        down = mirror_capture(17.0, 10.6, scale=1.0)
        self.assertEqual(judge.judge(level, down, None, None, None, None)["P1"]["verdict"], "UNASSESSED")
        self.assertEqual(judge.judge(level, None, None, None, None, None)["P1"]["verdict"], "UNASSESSED")

    def test_p3_trial_capture_as_capture1(self):
        # Decoded values of the 2026-12-04 desktop trial (P3 avatar, scale 1.2012, mirror): P2 and H1 hold, mirror view mode 2.
        s = 1.2012
        trial = {"cards": [entry(20, True, normal_len=1.201, world_scale=s, pitch=9.3), entry(21, True, normal_len=1.201, world_scale=s),
                           entry(22, True, normal_len=120.15, world_scale=s), entry(24, True, normal_len=1.201, world_scale=s),
                           entry(25, True, world_scale=s, pitch=11.1)]}
        out = judge.judge(trial, None, None, None, None, None)
        self.assertEqual([out[k]["verdict"] for k in ("capture1_scale", "P2", "H1_H2", "view_desktop_mirror", "P1")],
                         ["PASS", "PASS", "PASS", "PASS", "UNASSESSED"])
        self.assertEqual(out["H1_H2"]["answer"], "H1")
        self.assertEqual((out["MC-1"]["verdict"], out["MC-1"]["status"]), ("UNASSESSED", 58))   # card 24 decoded; no receiver attested
        normalised = {"cards": [entry(20, True, normal_len=1.0, world_scale=s), entry(21, True, world_scale=s), entry(22, True, normal_len=100.0, world_scale=s)]}
        self.assertEqual(judge.judge(normalised, None, None, None, None, None)["P2"]["verdict"], "FAIL")

    def test_first_person_card_26(self):
        direct = {"cards": [entry(26, False, d_screen=0.0004)]}
        out = judge.judge(None, None, direct, None, None, None)
        self.assertEqual((out["view_normal_pass_and_head_chop"]["verdict"], out["P2_first_person"]["verdict"]), ("PASS", "PASS"))
        self.assertEqual(judge.judge(None, None, {"cards": [entry(26, True)]}, None, None, None)["view_normal_pass_and_head_chop"]["verdict"], "UNASSESSED")
        self.assertEqual(judge.judge(None, None, {"cards": [entry(25, False)]}, None, None, None)["view_normal_pass_and_head_chop"]["verdict"], "UNASSESSED")
        wrong_pass = {"cards": [entry(26, False, mirror_mode=2)]}
        self.assertEqual(judge.judge(None, None, wrong_pass, None, None, None)["view_normal_pass_and_head_chop"]["verdict"], "FAIL")
        normalised = {"cards": [entry(26, False, normal_len=1.0)]}
        self.assertEqual(judge.judge(None, None, normalised, None, None, None)["P2_first_person"]["verdict"], "FAIL")
        scale_one = {"cards": [entry(26, False, normal_len=1.0, world_scale=1.0)]}
        self.assertEqual(judge.judge(None, None, scale_one, None, None, None)["P2_first_person"]["verdict"], "UNASSESSED")

    def test_camera_and_vr_captures(self):
        photo = {"cards": [entry(20, False, camera_mode=1, d_photo=0.0002)]}
        self.assertEqual(judge.judge(None, None, None, photo, None, None)["view_handheld_camera"]["verdict"], "PASS")
        # A card seen in a mirror inside the photo is drawn by the mirror camera (about 2 m from the photo camera): not used, not a FAIL.
        with_mirror = {"cards": photo["cards"] + [entry(20, True, mirror_mode=2, camera_mode=2, d_photo=1.9)]}
        out = judge.judge(None, None, None, with_mirror, None, None)["view_handheld_camera"]
        self.assertEqual((out["verdict"], out["mirrored_cards_not_used"]), ("PASS", [(2, 2)]))
        only_mirror = {"cards": [entry(20, True, mirror_mode=2, camera_mode=2, d_photo=1.9)]}
        self.assertEqual(judge.judge(None, None, None, only_mirror, None, None)["view_handheld_camera"]["verdict"], "UNASSESSED")
        wrong = {"cards": [entry(20, False, camera_mode=0, d_photo=0.0)]}
        self.assertEqual(judge.judge(None, None, None, wrong, None, None)["view_handheld_camera"]["verdict"], "FAIL")

    def test_camera_p5_uses_the_shader_mirror_mode_and_skips_card_24(self):
        # The 2026-12-04 photo: drawn directly by the photo camera (mirror mode 0, d_photo 0) but the saved image is flipped,
        # so the decoder reads every card as a mirror image. Card 24 has no receiver, so its effect is off.
        flipped = {"cards": [entry(i, True, mirror_mode=0, camera_mode=2, d_photo=0.0) for i in (20, 21, 22, 23, 25)]
                   + [entry(24, True, mirror_mode=0, camera_mode=2, d_photo=0.0, view_valid=0)]}
        out = judge.judge(None, None, None, flipped, None, None)
        self.assertEqual(out["view_handheld_camera"]["verdict"], "UNASSESSED")       # P4 rule (image handedness), kept as it was
        self.assertEqual((out["view_handheld_camera_p5"]["verdict"], out["view_handheld_camera_p5"]["cards"]), ("PASS", [20, 21, 22, 23, 25]))
        mirror_only = {"cards": [entry(20, True, mirror_mode=2, camera_mode=2, d_photo=1.3)]}
        self.assertEqual(judge.judge(None, None, None, mirror_only, None, None)["view_handheld_camera_p5"]["verdict"], "UNASSESSED")
        not_camera = {"cards": [entry(20, True, mirror_mode=0, camera_mode=0, d_photo=0.0)]}
        self.assertEqual(judge.judge(None, None, None, not_camera, None, None)["view_handheld_camera_p5"]["verdict"], "FAIL")
        only_24 = {"cards": [entry(24, False, camera_mode=2, d_photo=0.0, view_valid=0)]}
        self.assertEqual(judge.judge(None, None, None, only_24, None, None)["view_handheld_camera_p5"]["verdict"], "UNASSESSED")
        down, mirror = {"cards": [entry(26, False, stereo=1, ipd=0.063)]}, {"cards": [entry(20, True, mirror_mode=1, d_mirror=0.0316)]}
        out = judge.judge(None, None, None, None, judge.merge(down, mirror), None)
        self.assertEqual((out["VR_stereo"]["verdict"], out["view_VR_mirror"]["verdict"]), ("PASS", "PASS"))
        self.assertEqual(judge.judge(None, None, None, None, judge.merge(None, mirror), None)["VR_stereo"]["verdict"], "UNASSESSED")
        self.assertIsNone(judge.merge(None, None))


def png_with_text(width, height, text):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    raw = b"".join(b"\0" + b"\0\0\0" * width for _ in range(height))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
            + chunk(b"tEXt", text.encode()) + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


# Fake IDs are built at run time so that no ID-shaped literal sits in the repository (check_public_export.py).
FAKE_UUID = "-".join(c * n for c, n in zip("01234", (8, 4, 4, 4, 12)))
FAKE_LOG = """2026.12.04 18:29:05 Debug      -  Arg: --no-vr
2026.12.04 18:29:07 Debug      -  [UserInfoLogger] Environment Info:
    VRChat Build: 2026.4.2p1-1954-15415d008d-Release
    Unity Version: 6000.0.67f1-DWR
    Store: Steam
    Platform: standalonewindows
    Device Model: SomeVendor Desktop XYZ
    Graphics Device Version: Direct3D 11.0 [level 11.1]
    XR Device: None
2026.12.04 18:29:20 Debug      -  [Behaviour] Joining wrld_{id}:12345~private(usr_{id})
2026.12.04 18:29:21 Debug      -  [Behaviour] Entering Room: Secret World Name
2026.12.04 18:29:27 Debug      -  [Behaviour] Switching SomeDisplayName to avatar MyOwnAvatarName
2026.12.04 18:29:51 Debug      -  [Behaviour] Switching SomeDisplayName to avatar SDK: VLatClientDiagnosticP4
2026.12.04 18:29:52 Debug      -  Loading Avatar Data:local:sdk_VLatClientDiagnosticP4
2026.12.04 18:30:10 Debug      -  [Behaviour] Switching OtherPlayer to avatar avtr_{id}
2026.12.04 18:40:00 Debug      -  [Behaviour] OnPlayerLeft SomeDisplayName (usr_{id})
""".replace("{id}", FAKE_UUID)
SECRETS = ("SomeDisplayName", "MyOwnAvatarName", "OtherPlayer", "Secret World Name", "wrld_", "usr_", "avtr_", FAKE_UUID, "SomeVendor", "Author")


class FillAttestationTests(unittest.TestCase):
    def test_fills_metadata_and_never_copies_names_or_ids(self):
        with tempfile.TemporaryDirectory() as tmp:
            tmp = Path(tmp)
            (tmp / "logs").mkdir()
            (tmp / "logs/output_log_2026-12-04_18-29-01.txt").write_text(FAKE_LOG, encoding="utf-8")
            (tmp / "logs/output_log_2026-12-04_14-16-29.txt").write_text("2026.12.04 14:16:30 Debug - x\n2026.12.04 14:34:00 Debug - y\n")
            files = {}
            for name, stamp in (("capture1", "183155"), ("capture2", "183206"), ("capture3", "183224")):
                files[name] = tmp / ("Screenshot 2026-12-04 %s.png" % stamp)
                files[name].write_bytes(png_with_text(4, 3, "Author\0SomeDisplayName wrld_" + FAKE_UUID + " Secret World Name"))
            template = json.loads((HERE / "attestation-template.json").read_text(encoding="utf-8"))
            out = fill.fill(template, files, tmp / "logs", 1.2, "owner", None)
        text = json.dumps(out, ensure_ascii=False)
        for secret in SECRETS:
            self.assertNotIn(secret, text)
        self.assertEqual(out["date"], "2026-12-04")
        self.assertEqual(out["client_build"],
                         "2026.4.2p1-1954-15415d008d-Release (Unity 6000.0.67f1-DWR, Steam, standalonewindows, Direct3D 11.0 [level 11.1])")
        self.assertEqual(out["avatar"], "SDK: VLatClientDiagnosticP4 (Build & Test, local:sdk_, not uploaded)")
        self.assertEqual(out["metadata"]["log_file"], "output_log_2026-12-04_18-29-01.txt")
        self.assertEqual((out["capture1"]["captured_at"], out["capture1"]["captured_at_source"]), ("2026-12-04T18:31:55", "file name"))
        self.assertEqual((out["capture3"]["mode"], out["capture1"]["image_size"]), ("Desktop", [4, 3]))
        self.assertEqual(out["capture1"]["avatar_scale_setting"], 1.2)
        for human in (out["capture2"]["head_tilt_visible_in_mirror"], *out["visual"].values()):
            self.assertIsNone(human)
        # metadata fills the header, not the visual items, so the attestation is not complete
        self.assertFalse(judge.judge(None, None, None, None, None, out)["attestation_complete"])
        out["visual"].update(long_arm_centred=True, aiming_rings_concentric=True, proof_texture_seen=True,
                             negative_tile_colour="magenta", s1_tile_colour="cyan")
        out["capture2"]["head_tilt_visible_in_mirror"] = False
        del out["visual"]["blink_seen"]
        self.assertFalse(judge.judge(None, None, None, None, None, out)["attestation_complete"])
        out["visual"]["blink_seen"] = False
        self.assertTrue(judge.judge(None, None, None, None, None, out)["attestation_complete"])
        out["capture2"]["head_tilt_visible_in_mirror"] = None
        self.assertFalse(judge.judge(None, None, None, None, None, out)["attestation_complete"])

    def test_capture_time_from_vrchat_photo_names(self):
        for name in ("VRChat_2026-12-04_18-40-12.345_1920x1080.png", "VRChat_1920x1080_2026-12-04_18-40-12.345.png"):
            self.assertEqual(fill.NAME_TIME.search(name).groups(), ("2026", "12", "04", "18", "40", "12"))

    def test_vr_from_xr_device(self):
        with tempfile.TemporaryDirectory() as tmp:
            log = Path(tmp) / "output_log_x.txt"
            log.write_text(FAKE_LOG.replace("Arg: --no-vr", "Arg: --foo").replace("XR Device: None", "XR Device: OpenXR Display"))
            self.assertEqual(fill.read_log(log, fill.dt.datetime(2026, 12, 4, 18, 35))["mode"], "VR (XR device: OpenXR Display)")
            # a test avatar loaded after the capture is not reported
            self.assertIsNone(fill.read_log(log, fill.dt.datetime(2026, 12, 4, 18, 29, 40))["local_test_avatar"])


class MaterialContactsSdkTests(unittest.TestCase):
    @staticmethod
    def project(root, version, inputs=True, include=False):
        for name in mc_sdk.PACKAGES:
            (root / "Packages" / name).mkdir(parents=True)
            (root / "Packages" / name / "package.json").write_text(json.dumps({"name": name, "version": version}))
        if include:
            (root / "Packages" / mc_sdk.CONTACTS_INCLUDE).parent.mkdir(parents=True)
            (root / "Packages" / mc_sdk.CONTACTS_INCLUDE).write_text("// contacts")
        if inputs:
            (root / "client-p4-inputs.json").write_text("{}")
        return root

    def test_replaces_only_the_sdk_packages(self):
        with tempfile.TemporaryDirectory() as tmp:
            tmp = Path(tmp)
            sdk = self.project(tmp / "sdk", "3.10.6", inputs=False, include=True)
            p4 = self.project(tmp / "p4", "3.10.5")
            (p4 / "Assets").mkdir()
            (p4 / "Assets/keep.txt").write_text("keep")
            record = mc_sdk.use_sdk(sdk, p4)
            self.assertEqual((record["sdk_before"]["com.vrchat.base"]["version"], record["sdk_after"]["com.vrchat.avatars"]["version"]),
                             ("3.10.5", "3.10.6"))
            self.assertTrue(record["contacts_include_present"])
            self.assertEqual((p4 / "Assets/keep.txt").read_text(), "keep")
            self.assertTrue((p4 / "material-contacts-sdk.json").is_file())

    def test_refuses_old_or_mixed_sdk_and_unprepared_projects(self):
        with tempfile.TemporaryDirectory() as tmp:
            tmp = Path(tmp)
            p4 = self.project(tmp / "p4", "3.10.5")
            old = self.project(tmp / "old", "3.10.5", inputs=False)
            with self.assertRaises(SystemExit):
                mc_sdk.use_sdk(old, p4)
            mixed = self.project(tmp / "mixed", "3.10.6", inputs=False)
            (mixed / "Packages/com.vrchat.avatars/package.json").write_text(json.dumps({"version": "3.10.5"}))
            with self.assertRaises(SystemExit):
                mc_sdk.use_sdk(mixed, p4)
            new = self.project(tmp / "new", "3.11.0", inputs=False)
            with self.assertRaises(SystemExit):
                mc_sdk.use_sdk(new, self.project(tmp / "plain", "3.10.5", inputs=False))
            self.assertEqual(mc_sdk.use_sdk(new, p4)["sdk_after"]["com.vrchat.base"]["version"], "3.11.0")


class TileColourTests(unittest.TestCase):
    @staticmethod
    def card_with_header(s1, negative, mirror):
        import card_p3
        px, margin = 6, 60
        bits = card_p3.word(card_p3.pack({"card_id": 20}))
        image = card_p3.render(bits, px, mirror=mirror, margin=margin, rng=np.random.default_rng(1))
        colour = {"cyan": (0, 250, 250), "magenta": (250, 0, 250)}
        for (x0, x1), name in (((24, 28), s1), ((28, 32), negative)):
            for gx in range(x0, x1):
                x = margin + ((card_p3.GRID_W - gx - 1) if mirror else gx) * px
                image[margin - 6 * px:margin, x:x + px] = colour[name]
        return image

    def test_reads_the_tiles_of_normal_and_mirrored_cards(self):
        import card_p3
        for mirror in (False, True):
            image = self.card_with_header("cyan", "magenta", mirror)
            found = card_p3.decode_all(image)
            self.assertEqual(len(found), 1)
            out = tiles.tile_colours(image, found[0]["corners"])
            self.assertEqual((out["s1"], out["negative"], found[0]["mirrored"]), ("cyan", "magenta", mirror))
        image = self.card_with_header("magenta", "cyan", False)
        out = tiles.tile_colours(image, card_p3.decode_all(image)[0]["corners"])
        self.assertEqual((out["s1"], out["negative"]), ("magenta", "cyan"))

    def test_summary_needs_every_card_to_agree(self):
        one = {"cards": [{"s1": "cyan", "negative": "magenta"}, {"s1": "cyan", "negative": "magenta"}]}
        self.assertEqual(tiles.summary([one])["negative_tile_colour"], "magenta")
        bad = {"cards": [{"s1": "cyan", "negative": "cyan"}]}
        self.assertIsNone(tiles.summary([one, bad])["negative_tile_colour"])


class PreflightCheckTests(unittest.TestCase):
    EXPECTED = {"card26": {"column_length_H1": 1.0, "normal_length_per_avatar_scale": 1.0, "world_scale_per_avatar_scale": 1.0, "s1_ratio": 1.0}}
    VIEW = {"card": 26, "avatar_scale": 1.0, "head_proxy_view": [0.0, 80.0]}

    def payload(self, card_id=26, **change):
        p = dict(card_id=card_id, col_x=1.0, col_y=1.0, col_z=1.0, normal_len=1.0, world_scale=1.0, s1_ratio=1.0, yaw=0.0, pitch=80.0,
                 mirror_mode=0, camera_mode=0, face_mirror=0, stereo=0, eye_index=2, d_mirror=0.0, d_screen=0.0, d_photo=0.0,
                 d_mid_screen=0.0, ipd=0.0, status=10, view_valid=1)
        p.update(change)
        return p

    def test_first_person_checks(self):
        good = [{"payload": self.payload(), "mirrored": False}]
        self.assertEqual(collect.check_first_person(self.VIEW, good, self.EXPECTED), [])
        self.assertTrue(collect.check_first_person(self.VIEW, [], self.EXPECTED))
        self.assertTrue(collect.check_first_person(self.VIEW, good * 2, self.EXPECTED))
        self.assertTrue(collect.check_first_person(self.VIEW, [{"payload": self.payload(), "mirrored": True}], self.EXPECTED))
        self.assertTrue(collect.check_first_person(self.VIEW, good + [{"payload": self.payload(21), "mirrored": False}], self.EXPECTED))
        self.assertTrue(collect.check_first_person(self.VIEW, [{"payload": self.payload(pitch=70.0), "mirrored": False}], self.EXPECTED))

    def test_isolated_card_must_not_be_mirrored(self):
        decoded = {"accepted": True, "mirrored": True, "payload": self.payload()}
        self.assertEqual(collect.check_card_image(self.VIEW, decoded, self.EXPECTED), ["seen mirrored"])
        decoded["mirrored"] = False
        self.assertEqual(collect.check_card_image(self.VIEW, decoded, self.EXPECTED), [])


if __name__ == "__main__":
    unittest.main()
