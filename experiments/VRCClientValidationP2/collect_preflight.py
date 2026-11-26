#!/usr/bin/env python3
"""P2 の Unity 事前確認（preflight）の出力を選別して results/<名前>/ に保存する。実機の証拠ではない。

card 画像（PNG）、preflight-p2.json と client-p2-inputs.json（個人パスは伏字）、各 card の復号結果、要約、SHA256SUMS を書く。
既存の結果フォルダは上書きしない。

    python3 experiments/VRCClientValidationP2/collect_preflight.py --project <TEMP の P2 プロジェクト> --name <結果フォルダ名>
"""
from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1] / "scripts"))
sys.path.insert(0, str(HERE))
import decode_card_p2  # noqa: E402
import vlat_release  # noqa: E402


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--project", type=Path, required=True)
    p.add_argument("--name", required=True)
    a = p.parse_args()
    src = a.project / "results-client-p2-preflight"
    out = HERE / "results" / a.name
    if out.exists():
        raise SystemExit(f"refusing to overwrite {out}")
    if (src / "FAILED.txt").exists():
        raise SystemExit("preflight failed: " + (src / "FAILED.txt").read_text()[:400])
    out.mkdir(parents=True)
    for png in sorted(src.glob("*.png")):
        shutil.copy2(png, out / png.name)
    for path, name in ((src / "preflight-p2.json", "preflight-p2.json"), (a.project / "client-p2-inputs.json", "client-p2-inputs.json")):
        (out / name).write_text(vlat_release.redact_personal_paths(path.read_text(encoding="utf-8"))[0], encoding="utf-8")
    pre = json.loads((out / "preflight-p2.json").read_text())
    rows = []
    for png in sorted(out.glob("p2card*-scale*.png")):
        scale = float(png.stem.split("-scale")[1])
        r = decode_card_p2.decode(png, None, scale)
        r["evidence_source"] = "UnityEditorPreflight"
        r["input_png"] = png.name
        (out / (png.stem + ".decoded.json")).write_text(json.dumps(r, indent=2, allow_nan=False) + "\n")
        ref = r.get("reference", {})
        rows.append(f"| {r['card_id']} | {scale:g} | {r['normal_length']:.6g} | {r['tangent_length']:.6g} | {r['s1_world_length_m'] * 1000:.5f} | "
                    f"{', '.join(f'{x:.6g}' for x in r['model_column_lengths'])} | "
                    + (f"normal {ref['normal_length_ratio']:.6g}, S1 {ref['s1_world_length_ratio']:.6g}" if ref else "blend card: recorded only") + " |")
    lines = ["# P2 preflight (Unity Editor only, NOT VRChat client evidence)", "",
             f"- Unity {pre['unity']}, {pre['gpu']}, {pre['graphics_api']}; AssetBundle (Player shader compile) built: {pre['unity_player_assetbundle_built']}",
             f"- Component types on the P2 avatar: {', '.join(pre['component_types'])}",
             f"- SDK Build & Test: {pre['sdk_build_and_test']}; client items: {pre['client_P2_items']}", "",
             "| card | avatar scale | normalOS length | tangentOS length | S1 world delta (mm) | model column lengths | ratio vs expectation |",
             "|---|---|---|---|---|---|---|"] + rows
    (out / "summary.md").write_text("\n".join(lines) + "\n")
    for f in out.iterdir():
        f.chmod(0o644)
    sums = [f"{hashlib.sha256(f.read_bytes()).hexdigest()}  results/{out.name}/{f.name}" for f in sorted(out.iterdir())]
    (out / "SHA256SUMS").write_text("\n".join(sums) + "\n")
    print((out / "summary.md").read_text())
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
