#!/usr/bin/env python3
"""Keyform GPU 最小実験の隔離プロジェクトを、存在しない新規フォルダへ作る。

- ProjectSettings は既存の凍結実験 experiments/VRCHeadFrame（Unity 2022.3.22f1、Built-in）から複製する（元は変更しない）。
- VLat.Core のソース（Packages/jp.vlat.core/Runtime/Core）を無変更で Assets/VLatCoreCopy/ へ複製し、SHA-256 を記録する。
- UPM は Unity 組込みモジュールと com.unity.nuget.newtonsoft-json 3.2.1（Core の依存）だけ。SDK・UniVRM・lilToon は入れない。
- リポジトリ・VLatProject・既存の実験プロジェクトは開かない。

使い方:
    python3 experiments/KeyformGpuMin/prepare_project.py --output <新しいフォルダ（Windows側のTEMPなど）>
"""
from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import subprocess
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
MODULES = ["com.unity.modules.animation", "com.unity.modules.imageconversion", "com.unity.modules.ui",
           "com.unity.modules.uielements", "com.unity.modules.imgui", "com.unity.modules.jsonserialize"]


def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def prepare(output: Path) -> dict:
    output = output.resolve()
    if output.exists():
        raise SystemExit(f"refusing existing output: {output}")
    if output == REPO or REPO in output.parents:
        raise SystemExit("the staging project must be outside the repository")
    output.mkdir(parents=True)
    shutil.copytree(REPO / "experiments/VRCHeadFrame/ProjectSettings", output / "ProjectSettings")
    (output / "Packages").mkdir()
    deps = {m: "1.0.0" for m in MODULES}
    deps["com.unity.nuget.newtonsoft-json"] = "3.2.1"
    (output / "Packages/manifest.json").write_text(json.dumps({"dependencies": deps}, indent=2) + "\n")
    shutil.copytree(HERE / "Assets", output / "Assets")
    core_src = REPO / "Packages/jp.vlat.core/Runtime/Core"
    core_dst = output / "Assets/VLatCoreCopy"
    shutil.copytree(core_src, core_dst)
    core = {p.relative_to(core_src).as_posix(): sha(p) for p in sorted(core_src.rglob("*")) if p.is_file()}
    for rel, digest in core.items():
        if sha(core_dst / rel) != digest:
            raise SystemExit(f"Core copy mismatch: {rel}")
    for meta_dir in [p for p in (output / "Assets").rglob("*") if p.is_dir()] + [output / "Assets"]:
        for child in meta_dir.iterdir():
            meta = Path(str(child) + ".meta")
            if child.suffix == ".meta" or meta.exists():
                continue
            guid = hashlib.md5(("kf-gpu-min-" + child.relative_to(output).as_posix()).encode()).hexdigest()
            body = f"fileFormatVersion: 2\nguid: {guid}\n"
            if child.is_dir():
                body += "folderAsset: yes\n"
            meta.write_text(body)
    try:
        commit = subprocess.run(["git", "rev-parse", "HEAD"], cwd=REPO, capture_output=True, text=True, check=True).stdout.strip()
        dirty = subprocess.run(["git", "status", "--porcelain", "--", "experiments/KeyformGpuMin", "Packages/jp.vlat.core"],
                               cwd=REPO, capture_output=True, text=True, check=True).stdout.strip()
    except (OSError, subprocess.CalledProcessError):
        commit, dirty = "unknown", "unknown"
    inputs = {
        "experiment": "E1/E2/C3 KeyformGpuMin", "unity": "2022.3.22f1", "repository_commit": commit,
        "uncommitted_changes_in_experiment_or_core": bool(dirty) if dirty != "unknown" else "unknown",
        "packages": deps, "vlat_core_sources_sha256": core,
        "experiment_sources_sha256": {p.relative_to(HERE).as_posix(): sha(p) for p in sorted((HERE / "Assets").rglob("*")) if p.is_file()},
        "project_settings_from": "experiments/VRCHeadFrame/ProjectSettings",
    }
    (output / "kf-experiment-inputs.json").write_text(json.dumps(inputs, indent=2) + "\n")
    return inputs


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    inputs = prepare(args.output)
    print(f"prepared {args.output} (commit {inputs['repository_commit']}, {len(inputs['vlat_core_sources_sha256'])} Core files)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
