#!/usr/bin/env python3
"""P4 実機診断の隔離プロジェクトを新規 TEMP に作る（凍結済みの P0-S2-R1 を無変更で土台にし、P4 overlay を足す。P2・P3 の Prefab は入れない）。

P4 の Shader は P3 の ClientP3Card（VLP3）を変えずに使う。足すのは Editor コード ClientP4Setup.cs だけ（card 26 と一人称の preflight）。
SDK 取得元の Packages だけを読み、元 Assets・設定・アカウント・FBX はコピーしない（土台の prepare と同じ）。
出力先はリポジトリ外の、存在しないフォルダを指定する。

    python3 experiments/VRCClientValidationP4/prepare_client_p4_project.py --sdk-project <SDK 3.10.5 project> --output <new folder>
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
P3 = HERE.parent / "VRCClientValidationP3"


def prepare(sdk_project: Path, output: Path) -> None:
    helper = HERE.parent / "VRCClientValidation/prepare_client_project.py"
    spec = importlib.util.spec_from_file_location("client_prepare", helper)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    module.prepare(sdk_project, output)        # unchanged frozen preparation (S1 -> S2 -> P0-S2-R1)
    placed = {}
    # Shaders (P3, unchanged) next to the frozen ViewContext includes; Editor code inside the existing Editor assembly folder.
    for source, target_dir in ((P3 / "Overlay/ClientP3Card.cginc", "Assets/HeadFrame"), (P3 / "Overlay/ClientP3Card.shader", "Assets/HeadFrame"),
                               (HERE / "Overlay/Editor/ClientP4Setup.cs", "Assets/HeadFrame/Editor/P4")):
        target = output / target_dir / source.name
        if target.exists():
            raise SystemExit(f"P4 overlay would overwrite {target}")
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
        guid = hashlib.md5(("vlat-client-p4-" + source.name).encode()).hexdigest()
        Path(str(target) + ".meta").write_text(f"fileFormatVersion: 2\nguid: {guid}\n")
        placed[target_dir + "/" + source.name] = hashlib.sha256(source.read_bytes()).hexdigest()
    folder = output / "Assets/HeadFrame/Editor/P4"
    Path(str(folder) + ".meta").write_text(f"fileFormatVersion: 2\nguid: {hashlib.md5(b'vlat-client-p4-folder').hexdigest()}\nfolderAsset: yes\n")
    try:
        commit = subprocess.run(["git", "rev-parse", "HEAD"], cwd=REPO, capture_output=True, text=True, check=True).stdout.strip()
        dirty = bool(subprocess.run(["git", "status", "--porcelain", "--", str(HERE), str(P3 / "Overlay")], cwd=REPO,
                                    capture_output=True, text=True, check=True).stdout.strip())
    except (OSError, subprocess.CalledProcessError):
        commit, dirty = "unknown", None
    (output / "client-p4-inputs.json").write_text(json.dumps({
        "experiment": "P4 client diagnostic overlay (VLP3 cards, CRC-32; first-person card 26)", "repository_commit": commit,
        "overlay_uncommitted_changes": dirty, "unity": "2022.3.22f1", "sdk": "3.10.5",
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
