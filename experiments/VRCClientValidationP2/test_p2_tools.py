"""VLP2 復号器の正対照・負対照（合成 PNG。VRChat の観測結果ではない）。"""
import struct
import sys
import tempfile
import unittest
import zlib
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import decode_card_p2  # noqa: E402


def f2w(value):
    return struct.unpack("<I", struct.pack("<f", value))[0]


def png(words, flip=False):
    width, height = 272, 512
    rows = []
    for y in range(height):
        row = bytearray()
        for x in range(width):
            col = (width - 1 - x if flip else x) // 8 - 1
            index = y // 8 - 8
            bit = (words[index] >> col) & 1 if 0 <= col < 32 and 0 <= index < 56 else 0
            row.extend([255 * bit] * 3)
        rows.append(b"\x00" + row)

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(b"".join(rows))) + chunk(b"IEND", b""))


def card(card_id=10, normal_length=2.0, s1_world=(0.0115470, 0.0115470, 0.0115470)):
    w = [0] * 56
    w[0], w[1], w[2], w[3], w[4] = decode_card_p2.MAGIC, 1, card_id, 0, 2
    for i in range(5, 55):
        w[i] = f2w(0.0)
    w[19], w[20], w[21], w[22] = f2w(0), f2w(0), f2w(normal_length), f2w(normal_length)
    w[23], w[24], w[25], w[26], w[27] = f2w(normal_length), f2w(0), f2w(0), f2w(1), f2w(normal_length)
    for k, v in enumerate(s1_world):
        w[31 + k] = f2w(v)
    w[40], w[44], w[48] = f2w(1), f2w(1), f2w(1)
    w[55] = decode_card_p2.checksum(w)
    return w


class P2DecoderTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.folder = Path(self.temp.name)

    def tearDown(self):
        self.temp.cleanup()

    def write(self, data):
        path = self.folder / "card.png"
        path.write_bytes(data)
        return path

    def test_scale2_rigid_card_reference_ratios(self):
        r = decode_card_p2.decode(self.write(png(card())), avatar_scale=2.0)
        self.assertEqual(r["card_id"], 10)
        self.assertAlmostEqual(r["reference"]["normal_length_ratio"], 1.0, places=6)
        self.assertAlmostEqual(r["reference"]["s1_world_length_ratio"], 1.0, places=4)
        self.assertEqual(r["model_column_lengths"], [1.0, 1.0, 1.0])
        self.assertIn("UNASSESSED", r["acceptance_status"])

    def test_scaled_renderer_card_expects_100(self):
        r = decode_card_p2.decode(self.write(png(card(12, 100.0, (0.0057735,) * 3))), avatar_scale=1.0)
        self.assertAlmostEqual(r["reference"]["normal_length_ratio"], 1.0, places=6)

    def test_mirror_reflection_is_detected(self):
        r = decode_card_p2.decode(self.write(png(card(), flip=True)))
        self.assertTrue(r["orientation"]["reflected"])

    def test_v1_magic_is_rejected(self):
        w = card()
        w[0] = 0x564C4331
        w[55] = decode_card_p2.checksum(w)
        with self.assertRaises(ValueError):
            decode_card_p2.decode(self.write(png(w)))

    def test_bit_corruption_is_rejected(self):
        w = card()
        w[22] ^= 1
        with self.assertRaises(ValueError):
            decode_card_p2.decode(self.write(png(w)))


if __name__ == "__main__":
    unittest.main()
