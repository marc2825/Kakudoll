#!/usr/bin/env python3
"""P3 実機診断の隔離プロジェクトを新規 TEMP に作る（凍結済みの P0-S2-R1 を無変更で土台にし、P3 overlay を足す。P2 は入れない）。

SDK 取得元の Packages だけを読み、元 Assets・設定・アカウント・FBX はコピーしない（土台の prepare と同じ）。
出力先はリポジトリ外の、存在しないフォルダを指定する。

    python3 experiments/VRCClientValidationP3/prepare_client_p3_project.py --sdk-project <SDK 3.10.5 project> --output <new folder>
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import shutil
import subprocess
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]


def prepare(sdk_project: Path, output: Path) -> None:
    helper = HERE.parent / "VRCClientValidation/prepare_client_project.py"
    spec = importlib.util.spec_from_file_location("client_prepare", helper)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    module.prepare(sdk_project, output)        # unchanged frozen preparation (S1 -> S2 -> P0-S2-R1)
    placed = {}
    # Shaders next to the frozen ViewContext includes; Editor code inside the existing Editor assembly folder.
    for source, target_dir in ((HERE / "Overlay/ClientP3Card.cginc", "Assets/HeadFrame"), (HERE / "Overlay/ClientP3Card.shader", "Assets/HeadFrame"),
                               (HERE / "Overlay/Editor/ClientP3Setup.cs", "Assets/HeadFrame/Editor/P3")):
        target = output / target_dir / source.name
        if target.exists():
            raise SystemExit(f"P3 overlay would overwrite {target}")
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
        guid = hashlib.md5(("vlat-client-p3-" + source.name).encode()).hexdigest()
        Path(str(target) + ".meta").write_text(f"fileFormatVersion: 2\nguid: {guid}\n")
        placed[target_dir + "/" + source.name] = hashlib.sha256(source.read_bytes()).hexdigest()
    folder = output / "Assets/HeadFrame/Editor/P3"
    Path(str(folder) + ".meta").write_text(f"fileFormatVersion: 2\nguid: {hashlib.md5(b'vlat-client-p3-folder').hexdigest()}\nfolderAsset: yes\n")
    try:
        commit = subprocess.run(["git", "rev-parse", "HEAD"], cwd=REPO, capture_output=True, text=True, check=True).stdout.strip()
    except (OSError, subprocess.CalledProcessError):
        commit = "unknown"
    (output / "client-p3-inputs.json").write_text(json.dumps({
        "experiment": "P3 client diagnostic overlay (VLP3 cards, CRC-32)", "repository_commit": commit, "unity": "2022.3.22f1", "sdk": "3.10.5",
        "overlay_sha256": placed, "base": "experiments/VRCClientValidation (frozen, unchanged)",
        "client_results": "NOT RUN", "authentication": "human only", "upload": "not authorized"}, indent=2) + "\n")


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--sdk-project", type=Path, required=True)
    p.add_argument("--output", type=Path, required=True)
    a = p.parse_args()
    prepare(a.sdk_project.resolve(), a.output.resolve())
    print(a.output)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
