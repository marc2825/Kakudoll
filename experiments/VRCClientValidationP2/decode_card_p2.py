#!/usr/bin/env python3
"""VLP2（P2 診断 card）の PNG を復号する。画像の読取・射影・向きの照合は凍結済みの decode_card.py を再利用する。

復号できても判定は UNASSESSED。--avatar-scale を与えると、頭部剛体 card（10、12）の法線長と S1 差分の大きさを
期待値と比べた参考値を付ける（期待値: |normalOS| = アバタースケール x Renderer スケール、S1 world 差分 = 10 mm x アバタースケール）。

    python3 experiments/VRCClientValidationP2/decode_card_p2.py card.png --source VRChatClient --output card.json [--corners ...] [--avatar-scale 1]
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import math
import struct
from pathlib import Path

HERE = Path(__file__).resolve().parent
_spec = importlib.util.spec_from_file_location("decode_card_v1", HERE.parent / "VRCClientValidation/decode_card.py")
v1 = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(v1)

MAGIC = 0x564C5032
RENDERER_SCALE = {10: 1.0, 11: 1.0, 12: 100.0, 13: 1.0}
TEST_DELTA_M = 0.010


def checksum(words):
    value = 2166136261
    for w in words[:55]:
        value = ((value ^ w) * 16777619) & 0xFFFFFFFF
    return value


def decode(path: Path, corners=None, avatar_scale=None) -> dict:
    width, height, channels, pixels = v1.read_png(path)
    if corners is None:
        corners = [(-.5, -.5), (width - .5, -.5), (width - .5, height - .5), (-.5, height - .5)]
    mapping = v1.homography(corners)
    matches = []
    for rotate in range(4):
        for reflected in (False, True):
            def sample(u, v):
                if reflected:
                    u = 1 - u
                for _ in range(rotate):
                    u, v = 1 - v, u
                x, y = mapping(u, v)
                x, y = int(round(x)), int(round(y))
                if not (0 <= x < width and 0 <= y < height):
                    raise ValueError("card outside PNG")
                i = (y * width + x) * channels
                rgb = pixels[i:i + 3]
                if max(rgb) - min(rgb) > 30:
                    raise ValueError("colored payload cell")
                level = sum(rgb) / 3
                if 80 < level < 175:
                    raise ValueError("ambiguous cell")
                return int(level >= 175)
            try:
                words = [sum(sample((col + 1.5) / 34, (row + 8.5) / 64) << col for col in range(32)) for row in range(56)]
            except ValueError:
                continue
            if words[0] == MAGIC and words[1] == 1 and words[55] == checksum(words):
                matches.append((words, rotate, reflected))
    if len(matches) != 1:
        raise ValueError(f"valid orientation count {len(matches)}; checksum/magic/corners invalid")
    words, rotate, reflected = matches[0]
    f = [struct.unpack("<f", struct.pack("<I", w))[0] for w in words]
    nonfinite = [i for i in range(5, 55) if not math.isfinite(f[i])]
    for i in nonfinite:
        f[i] = str(f[i])
    r = dict(card_id=words[2], stereo_available=words[3], eye=words[4], mirror_mode=f[5], camera_mode=f[6], face_mode=f[7],
             status=f[8], context=f[9], weight=f[10], yaw=f[11], pitch=f[12], selected_position=f[13:16],
             s2_delta_world=f[16:19], normal_os=f[19:22], normal_length=f[22], tangent_os=f[23:26], tangent_w=f[26],
             tangent_length=f[27], s1_delta_object=f[28:31], s1_delta_world=f[31:34], s2_delta_object=f[34:37],
             model_origin=f[37:40], model_x=f[40:43], model_y=f[43:46], model_z=f[46:49],
             left_position=f[49:52], right_position=f[52:55], orientation=dict(quarter_turns=rotate, reflected=reflected),
             png_sha256=hashlib.sha256(path.read_bytes()).hexdigest(), words=words, nonfinite_float_word_indices=nonfinite)
    if not nonfinite:
        r["model_column_lengths"] = [math.sqrt(sum(c * c for c in col)) for col in (r["model_x"], r["model_y"], r["model_z"])]
        r["s1_world_length_m"] = math.sqrt(sum(c * c for c in r["s1_delta_world"]))
        if avatar_scale is not None and words[2] in (10, 12):
            expected_n = avatar_scale * RENDERER_SCALE[words[2]]
            r["reference"] = {
                "avatar_scale_reported_by_operator": avatar_scale,
                "normal_length_ratio": r["normal_length"] / expected_n,
                "s1_world_length_ratio": r["s1_world_length_m"] / (TEST_DELTA_M * avatar_scale),
                "note": "ratios near 1 support P2 (same linear transform, no normalisation) and S1 with sigma = |n'|; not a PASS by itself"}
    r["acceptance_status"] = "UNASSESSED: decode and checksum only; human provenance required"
    return r


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("png", type=Path)
    p.add_argument("--corners", nargs=8, type=float, metavar="XY")
    p.add_argument("--source", choices=["UnityEditorPreflight", "VRChatClient"], required=True)
    p.add_argument("--avatar-scale", type=float)
    p.add_argument("--output", type=Path, required=True)
    a = p.parse_args()
    corners = list(zip(a.corners[::2], a.corners[1::2])) if a.corners else None
    result = decode(a.png, corners, a.avatar_scale)
    result["evidence_source"] = a.source
    result["input_png"] = a.png.name
    if a.output.exists():
        raise SystemExit("refusing existing output")
    a.output.write_text(json.dumps(result, indent=2, allow_nan=False) + "\n")
    print(f"decoded P2 card={result['card_id']} |normalOS|={result['normal_length']} s1_world={result.get('s1_world_length_m')} ; UNASSESSED ({a.source})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
