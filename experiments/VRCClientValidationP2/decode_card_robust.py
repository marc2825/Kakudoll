#!/usr/bin/env python3
"""低解像度のスクリーンショットから VLC1（V1〜V10）・VLP2（P2）の card を読む補助ツール。判定は UNASSESSED のまま。

既存の decode_card.py / decode_card_p2.py は 1 画素の最近傍で読み、灰色に近いセルを拒否する（272×512 画素程度の撮影が前提）。
このツールは card の位置を色の枠（青・黄の縦帯、マゼンタの行）から見つけ、四隅を少しずつ動かして全セルを双線形補間で読み、
magic・版・checksum が合う語の組を数える。いちばん多くの当てはめで一致した組だけを採り、それを 34×64 セルのきれいな画像に
描き直して、既存の復号器でフィールドに分解する（フィールドの対応づけを二重に書かない）。

注意: checksum（語ごとの FNV、v ^ w を奇数倍）は各語の最上位ビット（float の符号）の誤りを偶数個なら見逃し、上位ビットほど
検出が弱い。少数の当てはめだけで一致した組は符号の読み違いを含みうるので、多数決の結果と、組どうしで値が違う語の一覧を出す。

    python3 experiments/VRCClientValidationP2/decode_card_robust.py screenshot.png --source VRChatClient --output-dir out/
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import itertools
import json
import struct
import tempfile
import zlib
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent


def _load(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


V1 = _load("decode_card_v1", HERE.parent / "VRCClientValidation/decode_card.py")
P2 = _load("decode_card_p2", HERE / "decode_card_p2.py")
MAGICS = {0x564C4331: "VLC1", 0x564C5032: "VLP2"}
COLS = (np.arange(32) + 1.5) / 34
ROWS = (np.arange(56) + 8.5) / 64


def fnv(words):
    value = 2166136261
    for w in words[:55]:
        value = ((value ^ w) * 16777619) & 0xFFFFFFFF
    return value


def load_rgb(path: Path) -> np.ndarray:
    width, height, channels, pixels = V1.read_png(path)
    return np.frombuffer(bytes(pixels), np.uint8).reshape(height, width, channels)[:, :, :3].astype(float)


def find_cards(rgb: np.ndarray):
    """マゼンタの行（card の 7 行目）と、その両端の青・黄の縦帯から、card のおおよその外枠を返す。"""
    r, g, b = rgb[:, :, 0], rgb[:, :, 1], rgb[:, :, 2]
    magenta = (r > 200) & (b > 200) & (g < 90)
    border = ((r > 190) & (g > 190) & (b < 110)) | ((b > 190) & (g < 180) & (r < 90))
    height, width = magenta.shape
    cards = []
    # マゼンタの行は傾いたり途切れたりする。2 画素膨らませた連結成分を 1 枚の card の 7 行目とみなす。
    grown = magenta.copy()
    for dy in (-2, -1, 1, 2):
        grown |= np.roll(magenta, dy, axis=0)
    for dx in (-2, -1, 1, 2):
        grown |= np.roll(grown, dx, axis=1)
    label = np.zeros(magenta.shape, np.int32)
    components = []
    for sy, sx in zip(*np.nonzero(grown)):
        if label[sy, sx]:
            continue
        label[sy, sx] = len(components) + 1
        stack, pixels = [(sy, sx)], []
        while stack:
            cy, cx = stack.pop()
            pixels.append((cy, cx))
            for ny, nx in ((cy + 1, cx), (cy - 1, cx), (cy, cx + 1), (cy, cx - 1)):
                if 0 <= ny < height and 0 <= nx < width and grown[ny, nx] and not label[ny, nx]:
                    label[ny, nx] = label[sy, sx]
                    stack.append((ny, nx))
        components.append(pixels)
    for pixels in components:
        core = [(py, px) for py, px in pixels if magenta[py, px]]
        if not core:
            continue
        ys = np.array([p[0] for p in core]); xs = np.array([p[1] for p in core])
        x0, x1 = int(xs.min()), int(xs.max())
        if x1 - x0 + 1 < 20 or (ys.max() - ys.min() + 1) > (x1 - x0 + 1) / 4:
            continue
        middle = (xs >= x0 + (x1 - x0) / 3) & (xs <= x1 - (x1 - x0) / 3)
        y = int(ys[middle].min()) if middle.any() else int(ys.min())
        if True:
            cell = (x1 - x0 + 1) / 32.0
            # 枠の縦帯: マゼンタの行の左右 3 セル以内で、下へ 10 セル以上続く列。
            def columns(lo, hi):
                hits = []
                for x in range(max(0, lo), min(width, hi)):
                    run_length = 0
                    for yy in range(y, min(height, y + int(60 * cell))):
                        if border[yy, x]:
                            run_length += 1
                        elif run_length > 0 and yy - y > run_length + 3:
                            break
                    if run_length > 10 * cell:
                        hits.append(x)
                return hits
            left_cols = columns(int(x0 - 3 * cell), x0 + 1)
            right_cols = columns(x1, int(x1 + 3 * cell) + 1)
            left = (min(left_cols) if left_cols else x0 - cell) - 0.5
            right = (max(right_cols) if right_cols else x1 + cell) + 1.5
            # 下端: 枠の列だけを下へたどり、2 行続けて途切れたところ（下の別の物体へは伸ばさない）。
            probe = left_cols + right_cols
            bottom, gap = y, 0
            for yy in range(y, min(height, y + int(70 * cell))):
                if any(border[yy, c] for c in probe):
                    bottom, gap = yy, 0
                else:
                    gap += 1
                    if gap > 2:
                        break
            bottom += 1.0
            row_h = (bottom - y) / 57.0
            cards.append(dict(left=left, right=right, top=y - 7 * row_h, bottom=bottom, cell_px=cell))
    return cards


def _bilinear(lum, x, y):
    height, width = lum.shape
    x0 = np.clip(np.floor(x).astype(int), 0, width - 2)
    y0 = np.clip(np.floor(y).astype(int), 0, height - 2)
    fx, fy = x - x0, y - y0
    return (lum[y0, x0] * (1 - fx) + lum[y0, x0 + 1] * fx) * (1 - fy) + (lum[y0 + 1, x0] * (1 - fx) + lum[y0 + 1, x0 + 1] * fx) * fy


def _levels(lum, left, right, top, bottom, skew, reflected, row_index):
    u = (1 - COLS) if reflected else COLS
    v = ROWS[row_index]
    x = left + u[None, :] * (right - left) - 0.5
    y = top + v[:, None] * (bottom - top) + (u[None, :] - 0.5) * skew - 0.5
    return _bilinear(lum, np.broadcast_to(x, (len(v), 32)), np.broadcast_to(y, (len(v), 32)))


def _words(levels, threshold):
    bits = (levels >= threshold).astype(np.uint64)
    return [int(sum(int(bits[r, c]) << c for c in range(32))) for r in range(bits.shape[0])]


def search(lum, card, span=None, step=None, skews=None):
    cell = card["cell_px"]
    # card が少し傾いている（左右で上下がずれる）場合に備え、セル 1 個ぶんまでの傾きも試す。
    skews = skews if skews is not None else ((0,) if cell < 2.5 else (-cell, -cell / 2, 0, cell / 2, cell))
    span = span if span is not None else max(1.5, 0.8 * cell)
    step = step if step is not None else max(0.25, cell / 8)
    offsets = np.arange(-span, span + 1e-9, step)
    groups = {}
    for reflected in (True, False):
        for dl, dr, dt, db, sk in itertools.product(offsets, offsets, offsets, offsets, skews):
            geometry = (card["left"] + dl, card["right"] + dr, card["top"] + dt, card["bottom"] + db, sk)
            head = _levels(lum, *geometry, reflected, [0, 1])
            if not any(_words(head, t)[0] in MAGICS and _words(head, t)[1] == 1 for t in (110, 127.5, 145)):
                continue
            levels = _levels(lum, *geometry, reflected, list(range(56)))
            for threshold in (110, 127.5, 145):
                words = _words(levels, threshold)
                if words[0] in MAGICS and words[1] == 1 and words[55] == fnv(words):
                    g = groups.setdefault(tuple(words), dict(fits=0, thresholds=set(), margin=0.0, reflected=reflected, geometry=geometry))
                    g["fits"] += 1
                    g["thresholds"].add(threshold)
                    margin = float(np.min(np.abs(levels - threshold)))
                    if margin > g["margin"]:
                        g["margin"], g["geometry"] = margin, geometry
    return sorted(groups.items(), key=lambda kv: (-kv[1]["fits"], -kv[1]["margin"]))


def _write_png(path: Path, gray: np.ndarray):
    height, width = gray.shape
    rgb = np.repeat(gray[:, :, None], 3, axis=2).astype(np.uint8)
    raw = b"".join(b"\x00" + rgb[y].tobytes() for y in range(height))

    def chunk(tag, body):
        return struct.pack(">I", len(body)) + tag + body + struct.pack(">I", zlib.crc32(tag + body) & 0xFFFFFFFF)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)) +
                     chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def reconstruct(words, path: Path):
    """34×64 セル（1 セル 8 画素）の白黒の card を描く。payload の外は黒。既存の復号器で読むためだけの画像。"""
    cells = np.zeros((64, 34), np.uint8)
    for row, word in enumerate(words):
        for col in range(32):
            cells[row + 8, col + 1] = 255 if (word >> col) & 1 else 0
    _write_png(path, np.kron(cells, np.ones((8, 8), np.uint8)))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("png", type=Path)
    parser.add_argument("--source", choices=["UnityEditorPreflight", "VRChatClient"], required=True)
    parser.add_argument("--output-dir", type=Path, required=True)
    parser.add_argument("--avatar-scale", type=float, help="P2 card の期待値との比を付ける（操作者が確認したアバタースケール）")
    args = parser.parse_args()
    if args.output_dir.exists() and any(args.output_dir.iterdir()):
        raise SystemExit("refusing non-empty output directory")
    args.output_dir.mkdir(parents=True, exist_ok=True)
    rgb = load_rgb(args.png)
    lum = rgb.mean(axis=2)
    shot_hash = hashlib.sha256(args.png.read_bytes()).hexdigest()
    summary = []
    for index, card in enumerate(find_cards(rgb)):
        ranked = search(lum, card)
        entry = dict(index=index, approx_box=[round(card[k], 2) for k in ("left", "top", "right", "bottom")],
                     cell_px=round(card["cell_px"], 2), valid_word_sets=len(ranked))
        if not ranked:
            entry["result"] = "NO DECODE"
            summary.append(entry)
            continue
        words, best = ranked[0]
        minor = ranked[1:]
        unstable = sorted({i for w, _ in minor for i in range(56) if w[i] != words[i]})
        with tempfile.TemporaryDirectory() as tmp:
            clean = Path(tmp) / "card.png"
            reconstruct(words, clean)
            decoded = (P2.decode(clean, None, args.avatar_scale) if words[0] == 0x564C5032 else V1.decode(clean))
        decoded.pop("png_sha256", None)
        decoded.pop("orientation", None)
        decoded.update(evidence_source=args.source, input_png=args.png.name, input_png_sha256=shot_hash,
                       robust_reconstruction=dict(majority_fits=best["fits"], thresholds=sorted(best["thresholds"]),
                                                  min_margin_levels=round(best["margin"], 1), reflected_in_screenshot=best["reflected"],
                                                  geometry_left_right_top_bottom_skew=[round(v, 3) for v in best["geometry"]],
                                                  other_valid_word_sets=[dict(fits=g["fits"], thresholds=sorted(g["thresholds"])) for _, g in minor],
                                                  words_differing_in_other_sets=unstable,
                                                  note="majority of checksum-valid fits; words listed as differing may carry sign/high-bit misreads"),
                       acceptance_status="UNASSESSED: robust decode of a low-resolution capture; human provenance required")
        name = f"card{decoded['card_id']:02d}-robust.json"
        (args.output_dir / name).write_text(json.dumps(decoded, indent=2, allow_nan=False) + "\n")
        entry.update(result=MAGICS[words[0]], card_id=decoded["card_id"], json=name, majority_fits=best["fits"],
                     reflected=best["reflected"], words_differing_in_other_sets=unstable)
        summary.append(entry)
    (args.output_dir / "robust-summary.json").write_text(json.dumps(dict(input_png=args.png.name, input_png_sha256=shot_hash,
                                                                       cards=summary), indent=2) + "\n")
    for entry in summary:
        print(entry.get("card_id", "?"), entry["result"], entry.get("majority_fits", ""), entry["approx_box"])
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
