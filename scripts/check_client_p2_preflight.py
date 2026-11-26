#!/usr/bin/env python3
"""P2 事前確認（Unity Editor）の保存結果を検査する。PNG を復号し直し、保存済みの復号結果と語が一致するか、
頭部剛体 card（10、12）の法線長と S1 差分が期待値（スケール比 1）に一致するかを見る。実機の証拠ではない。

使い方: python3 scripts/check_client_p2_preflight.py experiments/VRCClientValidationP2/results/<dir>
"""
from __future__ import annotations

import importlib.util
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("decode_card_p2", ROOT / "experiments/VRCClientValidationP2/decode_card_p2.py")
dec = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(dec)


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    root = Path(sys.argv[1])
    problems, checked = [], 0
    for saved in sorted(root.glob("*.decoded.json")):
        data = json.loads(saved.read_text())
        png = root / data["input_png"]
        scale = float(png.stem.split("-scale")[1])
        again = dec.decode(png, None, scale)
        if again["words"] != data["words"]:
            problems.append(f"{saved.name}: re-decoded words differ")
        if data["evidence_source"] != "UnityEditorPreflight" or "UNASSESSED" not in data["acceptance_status"]:
            problems.append(f"{saved.name}: provenance / status changed")
        ref = data.get("reference")
        if data["card_id"] in (10, 12):
            if not ref or abs(ref["normal_length_ratio"] - 1) > 1e-4 or abs(ref["s1_world_length_ratio"] - 1) > 1e-4:
                problems.append(f"{saved.name}: ratio outside 1 +- 1e-4 ({ref})")
        if any(abs(x - 1) > 1e-4 for x in data["model_column_lengths"]):
            problems.append(f"{saved.name}: model column lengths {data['model_column_lengths']}")
        checked += 1
    if checked != 6:
        problems.append(f"expected 6 decoded cards, found {checked}")
    if problems:
        print("FAIL")
        for p in problems:
            print("  " + p)
        return 1
    print(f"PASS: {checked} P2 preflight cards re-decoded; head-rigid cards match |normalOS| = scale x renderer scale and the S1 delta "
          "(Unity Editor preflight, not client evidence)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
