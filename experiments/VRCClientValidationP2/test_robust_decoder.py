"""decode_card_robust の正対照・負対照と、checksum の弱点の記録（Unity 事前確認の PNG を縮小して使う。VRChat の観測結果ではない）。"""
import json
import struct
import sys
import tempfile
import unittest
import zlib
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import decode_card_robust as robust  # noqa: E402

PREFLIGHT = HERE / "results/2026-11-26-unity2022.3.22f1-preflight"


def write_png(path: Path, rgb: np.ndarray):
    height, width, _ = rgb.shape
    raw = b"".join(b"\x00" + rgb[y].astype(np.uint8).tobytes() for y in range(height))

    def chunk(tag, body):
        return struct.pack(">I", len(body)) + tag + body + struct.pack(">I", zlib.crc32(tag + body) & 0xFFFFFFFF)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)) +
                     chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def shrunk_card_on_canvas(factor: int, mirror: bool) -> np.ndarray:
    """272×512 の事前確認 card を factor 分の 1 に平均縮小（1 セル 8/factor 画素）し、灰色の背景に置く。"""
    card = robust.load_rgb(PREFLIGHT / "p2card12-scale1.png")
    if mirror:
        card = card[:, ::-1]
    h, w = card.shape[0] // factor, card.shape[1] // factor
    small = card[:h * factor, :w * factor].reshape(h, factor, w, factor, 3).mean(axis=(1, 3))
    canvas = np.full((h + 40, w + 40, 3), 90.0)
    canvas[20:20 + h, 20:20 + w] = small
    return canvas


class RobustDecoderTests(unittest.TestCase):
    def test_shrunk_and_mirrored_card_decodes_to_preflight_words(self):
        expected = json.loads((PREFLIGHT / "p2card12-scale1.decoded.json").read_text())["words"]
        for factor, mirror in ((4, True), (3, False)):
            with tempfile.TemporaryDirectory() as tmp:
                path = Path(tmp) / "shot.png"
                write_png(path, shrunk_card_on_canvas(factor, mirror))
                cards = robust.find_cards(robust.load_rgb(path))
                self.assertEqual(len(cards), 1, (factor, mirror))
                ranked = robust.search(robust.load_rgb(path).mean(axis=2), cards[0])
                self.assertTrue(ranked, (factor, mirror))
                words, info = ranked[0]
                self.assertEqual(list(words), expected, (factor, mirror))
                self.assertEqual(info["reflected"], mirror)

    def test_background_without_cards_finds_nothing(self):
        rng = np.random.default_rng(1)
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "noise.png"
            write_png(path, rng.integers(0, 256, (200, 300, 3)))
            self.assertEqual(robust.find_cards(robust.load_rgb(path)), [])

    def test_checksum_does_not_see_paired_sign_bit_errors(self):
        # 既知の弱点の記録: 語ごとの FNV（v ^ w を奇数倍）は最上位ビットの誤りを偶数個なら見逃す。多数決が必要な理由。
        words = json.loads((PREFLIGHT / "p2card10-scale1.decoded.json").read_text())["words"]
        self.assertEqual(robust.fnv(words), words[55])
        corrupted = list(words)
        corrupted[20] ^= 0x80000000
        corrupted[33] ^= 0x80000000
        self.assertEqual(robust.fnv(corrupted), words[55])
        corrupted[33] ^= 0x80000000
        self.assertEqual(robust.fnv(corrupted) ^ words[55], 0x80000000)


if __name__ == "__main__":
    unittest.main()
