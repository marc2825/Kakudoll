"""VLP3 card unit tests (NumPy only). The full acceptance sweep is sweep_decoder.py; these are fast checks."""
from __future__ import annotations

import math
import sys
import tempfile
import unittest
import zlib
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import card_p3 as card  # noqa: E402

SAMPLE = dict(card_id=10, mirror_mode=2, camera_mode=3, face_mirror=0, stereo=0, eye_index=2, view_valid=1,
              col_x=1.0, col_y=1.0, col_z=1.0, normal_len=100.00008, tangent_len=100.0, world_scale=1.0, s1_ratio=1.0,
              yaw=-2.8, pitch=1.2, d_mirror=0.0, d_screen=3.5, d_photo=0.0, d_mid_screen=0.0, ipd=0.0, status=0b00011000, time=4095.25)


class LayoutTests(unittest.TestCase):
    def test_counts(self):
        kinds = [card.cell_kind(x, y)[0] for y in range(card.GRID_H) for x in range(card.GRID_W)]
        self.assertEqual(kinds.count("data"), 3 * card.WORD_BITS)
        self.assertEqual(kinds.count("corner"), 16)
        self.assertEqual(card.DATA_W * card.DATA_H, 816)

    def test_copies(self):
        w = card.word(card.pack(SAMPLE))
        cells = card.data_cells(w)
        self.assertEqual(list(cells[:272]), w)
        self.assertEqual(list(cells[272:544][::-1]), w)
        self.assertEqual(list(1 - cells[544:]), w)


class QuantisationTests(unittest.TestCase):
    def test_roundtrip_within_step(self):
        out = card.unpack(card.pack(SAMPLE))
        for name in ("col_x", "normal_len", "world_scale", "s1_ratio"):
            self.assertLess(abs(math.log(out[name] / SAMPLE[name])), math.log(card.LOG14_BASE) / 2 + 1e-12, name)
        self.assertLess(abs(out["yaw"] - SAMPLE["yaw"]), 360 / 4096 / 2 + 1e-9)
        self.assertLess(abs(out["pitch"] - SAMPLE["pitch"]), 180 / 4095 / 2 + 1e-9)
        self.assertLess(abs(math.log(out["d_screen"] / 3.5)), math.log(1e8) / 4094 / 2 + 1e-12)
        self.assertEqual(out["d_mirror"], 0.0)
        self.assertEqual((out["card_id"], out["mirror_mode"], out["camera_mode"], out["version"]), (10, 2, 3, card.VERSION))
        self.assertEqual(out["time"], 4095.25)

    def test_invalid_values_are_zero_code(self):
        for bad in (float("nan"), float("inf"), 0.0, -1.0):
            self.assertEqual(card.quantise("log14", 14, bad), 0)
        self.assertIsNone(card.dequantise("log14", 0))

    def test_crc_matches_zlib(self):
        payload = card.pack(SAMPLE)
        crc = zlib.crc32(card.to_bytes(payload)) & 0xFFFFFFFF
        self.assertEqual(card.crc_bits(payload), [(crc >> (31 - i)) & 1 for i in range(32)])

    # Golden vector (frozen 2026-12-02). The shader preflight renders a card with the same fields and must decode to these 34 bytes.
    REFERENCE = {"card_id": 1, "col_x": 1.0, "col_y": 2.0, "col_z": 0.5, "yaw": 90.0, "pitch": -45.0, "time": 1.0}
    REFERENCE_HEX = "104010004202f7f8000000000000060020000000000000000000000800001aa6fc68"

    def test_golden_vector(self):
        self.assertEqual(card.to_bytes(card.word(card.pack(self.REFERENCE))).hex(), self.REFERENCE_HEX)


class DecoderTests(unittest.TestCase):
    def test_clean_and_degraded(self):
        rng = np.random.default_rng(7)
        w = card.word(card.pack(SAMPLE))
        for px, mirror in ((8, False), (4, True), (2.5, False), (2.5, True)):
            image = card.render(w, px, rotation_deg=rng.uniform(-15, 15), mirror=mirror, jitter=0.01, rng=rng)
            image = card.jpeg(card.blur(image, 0.7), 75)
            result = card.decode_image(image)
            self.assertTrue(result["accepted"], (px, mirror, result.get("reason")))
            self.assertEqual(list(result["bits"]), w)
            self.assertEqual(result["mirrored"], mirror)
            self.assertAlmostEqual(result["payload"]["normal_len"], 100.0, delta=0.5)

    def test_crc_rejects_single_bit_error_in_majority(self):
        w = np.array(card.word(card.pack(SAMPLE)), np.float64) * 2 - 1
        a, b, c = w.copy(), w.copy(), w.copy()
        a[5] = b[5] = c[5] = -a[5]                 # the same bit flipped in all copies: the majority is wrong
        self.assertFalse(card.decide(a, b, c)["accepted"])
        self.assertTrue(card.decide(a, b, c, use_crc=False)["accepted"])   # negative control: without the CRC a wrong value passes

    def test_noise_image_is_not_accepted(self):
        rng = np.random.default_rng(3)
        for _ in range(20):
            self.assertFalse(card.decode_image(rng.uniform(0, 255, (80, 110, 3)))["accepted"])

    def test_png_roundtrip(self):
        rng = np.random.default_rng(5)
        image = np.round(rng.uniform(0, 255, (9, 13, 3)))
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "t.png"
            card.write_png(path, image)
            self.assertTrue(np.array_equal(card.read_png(path), image))


class CaptureToolTests(unittest.TestCase):
    def test_decode_all_finds_every_card_including_mirrored(self):
        rng = np.random.default_rng(4)
        words = [card.word(card.pack({"card_id": i, "col_x": 1.0})) for i in (20, 21, 22)]
        images = [card.render(w, 4, rotation_deg=rng.uniform(-10, 10), mirror=(k == 1), rng=rng) for k, w in enumerate(words)]
        canvas = np.full((max(i.shape[0] for i in images) + 20, sum(i.shape[1] for i in images) + 40, 3), 90.0)
        x = 10
        for im in images:
            canvas[10:10 + im.shape[0], x:x + im.shape[1]] = im
            x += im.shape[1] + 10
        found = card.decode_all(card.jpeg(card.blur(canvas, 0.6), 85))
        self.assertEqual(sorted((r["payload"]["card_id"], r["mirrored"]) for r in found), [(20, False), (21, True), (22, False)])

    def test_decode_all_ignores_world_blobs_in_corner_colours(self):
        # A real capture had a green hill touching one corner and a large yellow edge of another object: the old search ran out of tries.
        rng = np.random.default_rng(8)
        words = [card.word(card.pack({"card_id": i})) for i in (30, 31)]
        images = [card.render(w, 2.7, rotation_deg=rng.uniform(-5, 5), mirror=True, rng=rng) for w in words]
        canvas = np.full((max(i.shape[0] for i in images) + 60, sum(i.shape[1] for i in images) + 80, 3), 90.0)
        canvas[:30, :] = (40, 160, 40)            # green background along the top
        canvas[:, :8] = (230, 220, 30)            # yellow strip at the left
        for k in range(240):                      # small blobs in corner colours, mostly green (the dithered hill gave 86 green fragments)
            y, x = rng.integers(0, canvas.shape[0] - 3), rng.integers(0, canvas.shape[1] - 3)
            canvas[y:y + 3, x:x + 3] = card.COLOURS["green"] if k % 3 else list(card.COLOURS.values())[rng.integers(0, 4)]
        x = 30
        for im in images:
            canvas[20:20 + im.shape[0], x:x + im.shape[1]] = im
            x += im.shape[1] + 10
        found = card.decode_all(card.jpeg(card.blur(canvas, 0.5), 90))
        self.assertEqual(sorted(r["payload"]["card_id"] for r in found), [30, 31])

    def test_judge_needs_evidence_and_recognises_h1(self):
        import judge_captures_p3 as judge
        empty = judge.judge(None, None, None, None)
        self.assertTrue(all(v["verdict"] == "UNASSESSED" for k, v in empty.items() if isinstance(v, dict)))

        def entry(card_id, mirrored, **fields):
            base = dict(mirror_mode=2, camera_mode=0, view_valid=1, d_mirror=0.0, d_screen=0.0, col_x=1.0, col_y=1.0, col_z=1.0,
                        normal_len=1.0, world_scale=1.0, pitch=0.0, status=10)
            base.update(fields)
            return {"card_id": card_id, "mirrored": mirrored, "fields": base}
        s = 1.3
        capture = {"cards": [entry(20, True, normal_len=s, world_scale=s, pitch=-25.0), entry(21, True, world_scale=s),
                             entry(22, True, normal_len=100 * s, world_scale=s), entry(25, False, mirror_mode=0, pitch=5.0)]}
        out = judge.judge(capture, None, None, {"capture1": {"looked_down_deg": 30}})
        self.assertEqual((out["P2"]["verdict"], out["H1_H2"]["answer"], out["P1"]["verdict"]), ("PASS", "H1", "PASS"))
        self.assertEqual(out["view_normal_pass_and_head_chop"]["capture"], "1")
        # Capture 1b (looking down about 50 deg): the chest card seen directly; it takes precedence over capture 1.
        down = {"cards": [entry(25, False, mirror_mode=0, d_screen=0.0005)]}
        with_1b = judge.judge(capture, None, None, None, down)
        self.assertEqual((with_1b["view_normal_pass_and_head_chop"]["verdict"], with_1b["view_normal_pass_and_head_chop"]["capture"]), ("PASS", "1b"))
        self.assertEqual(judge.judge({"cards": []}, None, None, None, None)["view_normal_pass_and_head_chop"]["verdict"], "UNASSESSED")
        normalised = {"cards": [entry(20, True, world_scale=s), entry(21, True, world_scale=s), entry(22, True, normal_len=100.0, world_scale=s)]}
        self.assertEqual(judge.judge(normalised, None, None, None)["P2"]["verdict"], "FAIL")

    def test_judge_with_card_24_decoded(self):
        # The first client trial (2026-12-04) decoded card 24 and the judge crashed: verdict() took the status byte as its own argument.
        import judge_captures_p3 as judge
        fields = dict(mirror_mode=2, camera_mode=0, view_valid=1, d_mirror=0.0, d_screen=1.8, col_x=1.0, col_y=1.0, col_z=1.0,
                      normal_len=1.2, world_scale=1.2, pitch=0.0, status=58)
        capture = {"cards": [{"card_id": 24, "mirrored": True, "fields": fields}]}
        self.assertEqual(judge.judge(capture, None, None, None)["MC-1"]["status"], 58)
        self.assertEqual(judge.judge(capture, None, None, {"capture1": {"material_contacts_receiver": True}})["MC-1"]["verdict"], "FAIL")


if __name__ == "__main__":
    unittest.main()
