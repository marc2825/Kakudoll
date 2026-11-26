#!/usr/bin/env python3
"""WSL から Windows の Unity 2022.3.22f1 で E1・E2・C3 と Player の測定を通しで行い、結果を選別して保存する。

手順: 新規 TEMP へ prepare_project.py → Editor（batch）で E2・E1・C3・bilinear → Windows Player 2 種（GPU skinning
on / off）をビルドして実行 → c3_dump.bin を crosscheck_e0.py で照合 → 選別した CSV・ログ（個人パスは伏字）を
results/<名前>/ へ書き、SHA256SUMS を作る。既存の結果フォルダは上書きしない。

使い方（リポジトリのルートで）:
    python3 experiments/KeyformGpuMin/run_all.py --name 2026-11-26-unity2022.3.22f1
"""
from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
sys.path.insert(0, str(REPO / "scripts"))
import vlat_release  # noqa: E402

UNITY = "/mnt/c/Program Files/Unity 2022.3.22f1/Editor/Unity.exe"


def win(path: Path) -> str:
    return subprocess.run(["wslpath", "-w", str(path)], capture_output=True, text=True, check=True).stdout.strip()


def run(cmd: list[str], timeout: int) -> int:
    print("$ " + " ".join(cmd[:2]) + " ...", flush=True)
    t0 = time.time()
    code = subprocess.run(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=timeout).returncode
    print(f"  exit {code} after {time.time() - t0:.0f} s", flush=True)
    return code


def redacted_copy(src: Path, dst: Path) -> None:
    text = src.read_text(encoding="utf-8", errors="replace")
    text = vlat_release.redact_personal_paths(text)[0]
    dst.write_text(text, encoding="utf-8")


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--name", required=True, help="results folder name under experiments/KeyformGpuMin/results/")
    p.add_argument("--stage-root", type=Path, default=None,
                   help="Windows-side folder for the TEMP project (default: the Windows %%TEMP%% folder)")
    p.add_argument("--unity", default=UNITY)
    p.add_argument("--quick", action="store_true")
    p.add_argument("--player-e1-only", action="store_true",
                   help="skip the Editor stage; build the Players and run only E1 in them (ROADMAP stage 2: Windows build)")
    a = p.parse_args()
    results = HERE / "results" / a.name
    if results.exists():
        raise SystemExit(f"refusing to overwrite {results}")
    stage_root = a.stage_root
    if stage_root is None:
        temp = subprocess.run(["cmd.exe", "/c", "echo %TEMP%"], capture_output=True, text=True, cwd="/mnt/c").stdout.strip()
        stage_root = Path(subprocess.run(["wslpath", "-u", temp], capture_output=True, text=True, check=True).stdout.strip())
    if not stage_root.is_dir():
        raise SystemExit(f"stage root does not exist: {stage_root}")
    stage = stage_root / ("KfGpuMin-" + time.strftime("%Y%m%d-%H%M%S"))
    subprocess.run([sys.executable, str(HERE / "prepare_project.py"), "--output", str(stage)], check=True)
    w = win(stage)
    q = ["-kfQuick", "1"] if a.quick else []
    editor_out = stage / "out-editor"
    if a.player_e1_only:
        return player_e1(a, stage, w, results)
    code = run([a.unity, "-batchmode", "-force-d3d11", "-projectPath", w, "-executeMethod",
                "KeyformGpuMin.EditorTools.KfBatch.RunBatch", "-kfOutput", win(stage) + "\\out-editor", "-kfStage", "all",
                "-logFile", w + "\\unity-editor.log"] + q, 7200)
    if code != 0:
        print("editor run failed; see", stage / "out-editor")
    code_b = run([a.unity, "-batchmode", "-force-d3d11", "-projectPath", w, "-executeMethod",
                  "KeyformGpuMin.EditorTools.KfBatch.BuildPlayers", "-kfOutput", w + "\\players", "-logFile", w + "\\unity-build.log"], 3600)
    player_codes = {}
    for kind, label in (("gpuskin", "player_gpuSkinning=on"), ("cpuskin", "player_gpuSkinning=off")):
        exe = stage / "players" / f"player-{kind}" / "KfPlayer.exe"
        if not exe.exists():
            player_codes[kind] = "NOT BUILT"
            continue
        player_codes[kind] = run([str(exe), "-batchmode", "-force-d3d11", "-kfOutput", w + f"\\out-player-{kind}", "-kfLabel", label,
                                  "-logFile", w + f"\\player-{kind}.log"] + q, 3600)
    results.mkdir(parents=True)
    copies = {
        "e2_attributes_editor.csv": editor_out / "e2_attributes.csv",
        "e1_accuracy.csv": editor_out / "e1_accuracy.csv",
        "e1_continuity.csv": editor_out / "e1_continuity.csv",
        "e1_multicamera.csv": editor_out / "e1_multicamera.csv",
        "e1_bilinear_vs_load.csv": editor_out / "e1_bilinear_vs_load.csv",
        "bilinear_precision_editor.csv": editor_out / "bilinear_precision.csv",
        "c3_strand.csv": editor_out / "c3_strand.csv",
        "editor_log.txt": editor_out / "editor_log.txt",
        "build_log.txt": stage / "players" / "build_log.txt",
        "kf-experiment-inputs.json": stage / "kf-experiment-inputs.json",
    }
    for kind in ("gpuskin", "cpuskin"):
        o = stage / f"out-player-{kind}"
        copies[f"e2_attributes_player_{kind}.csv"] = o / "e2_attributes.csv"
        copies[f"bilinear_precision_player_{kind}.csv"] = o / "bilinear_precision.csv"
        copies[f"perf_player_{kind}.csv"] = o / "perf.csv"
        copies[f"player_log_{kind}.txt"] = o / "player_log.txt"
    for name in ("HARNESS_FAILED.txt",):
        for src in [editor_out / name] + [stage / f"out-player-{k}" / name for k in ("gpuskin", "cpuskin")]:
            if src.exists():
                copies[f"{src.parent.name}-{name}"] = src
    missing = []
    for dst, src in copies.items():
        if not src.exists():
            missing.append(dst)
            continue
        if dst.endswith((".txt", ".json")):
            redacted_copy(src, results / dst)
        else:
            shutil.copy2(src, results / dst)
        (results / dst).chmod(0o644)
    cross = {}
    for kind in ("gpu", "cpu"):
        dump = editor_out / f"c3-{kind}" / "c3_dump.bin"
        if dump.exists():
            r = subprocess.run([sys.executable, str(HERE / "crosscheck_e0.py"), str(dump), "--csv", str(results / f"c3_crosscheck_editor_{kind}skin.csv")],
                               capture_output=True, text=True)
            cross[kind] = {"exit": r.returncode, "output": r.stdout.strip().splitlines(),
                           "dump_sha256": hashlib.sha256(dump.read_bytes()).hexdigest(), "dump_bytes": dump.stat().st_size}
    run_info = {"editor_exit": code, "build_exit": code_b, "player_exit": player_codes, "missing": missing, "crosscheck": cross,
                "quick": a.quick, "not_committed": "keyform-files/*.vlat.* and c3_dump.bin stay in the TEMP project (sizes and hashes recorded)"}
    (results / "run_info.json").write_text(json.dumps(run_info, indent=2) + "\n")
    chk = subprocess.run([sys.executable, str(REPO / "scripts/check_keyform_gpu_results.py"), str(results)], capture_output=True, text=True)
    (results / "checker_output.txt").write_text(chk.stdout + chk.stderr)
    sums = [f"{hashlib.sha256(f.read_bytes()).hexdigest()}  results/{a.name}/{f.name}" for f in sorted(results.iterdir())]
    (results / "SHA256SUMS").write_text("\n".join(sums) + "\n")
    print(json.dumps(run_info, indent=2))
    print("results:", results)
    return 0 if code == 0 and code_b == 0 and all(v == 0 for v in player_codes.values()) else 1


def player_e1(a, stage: Path, w: str, results: Path) -> int:
    code_b = run([a.unity, "-batchmode", "-force-d3d11", "-projectPath", w, "-executeMethod",
                  "KeyformGpuMin.EditorTools.KfBatch.BuildPlayers", "-kfOutput", w + "\\players", "-logFile", w + "\\unity-build.log"], 3600)
    codes = {}
    results.mkdir(parents=True)
    for kind, label in (("gpuskin", "player_gpuSkinning=on"), ("cpuskin", "player_gpuSkinning=off")):
        exe = stage / "players" / f"player-{kind}" / "KfPlayer.exe"
        if not exe.exists():
            codes[kind] = "NOT BUILT"
            continue
        codes[kind] = run([str(exe), "-batchmode", "-force-d3d11", "-kfStage", "e1", "-kfOutput", w + f"\\out-player-e1-{kind}",
                           "-kfLabel", label, "-logFile", w + f"\\player-e1-{kind}.log"], 3600)
        o = stage / f"out-player-e1-{kind}"
        for name in ("e1_accuracy.csv", "e1_continuity.csv", "e1_multicamera.csv", "e1_bilinear_vs_load.csv"):
            if (o / name).exists():
                shutil.copy2(o / name, results / name.replace(".csv", f"_player_{kind}.csv"))
        for name in ("player_log.txt", "HARNESS_FAILED.txt"):
            if (o / name).exists():
                redacted_copy(o / name, results / name.replace(".txt", f"_e1_{kind}.txt"))
    for name in ("kf-experiment-inputs.json",):
        redacted_copy(stage / name, results / name)
    redacted_copy(stage / "players" / "build_log.txt", results / "build_log.txt")
    # one combined accuracy table per Player for the checker (it reads e1_accuracy.csv)
    import csv as _csv
    rows, header = [], None
    for kind in ("gpuskin", "cpuskin"):
        f = results / f"e1_accuracy_player_{kind}.csv"
        if f.exists():
            with open(f, encoding="utf-8") as fh:
                r = list(_csv.reader(fh))
            header = r[0]
            rows += r[1:]
    if header:
        with open(results / "e1_accuracy.csv", "w", newline="", encoding="utf-8") as fh:
            wtr = _csv.writer(fh, lineterminator="\n")
            wtr.writerow(header)
            wtr.writerows(rows)
    for f in results.iterdir():
        f.chmod(0o644)
    (results / "run_info.json").write_text(json.dumps({"mode": "player-e1-only", "build_exit": code_b, "player_exit": codes}, indent=2) + "\n")
    chk = subprocess.run([sys.executable, str(REPO / "scripts/check_keyform_gpu_results.py"), str(results)], capture_output=True, text=True)
    (results / "checker_output.txt").write_text(chk.stdout + chk.stderr)
    sums = [f"{hashlib.sha256(f.read_bytes()).hexdigest()}  results/{results.name}/{f.name}" for f in sorted(results.iterdir())]
    (results / "SHA256SUMS").write_text("\n".join(sums) + "\n")
    print(chk.stdout)
    return 0 if code_b == 0 and all(v == 0 for v in codes.values()) else 1


if __name__ == "__main__":
    raise SystemExit(main())
