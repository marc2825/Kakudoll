#!/usr/bin/env python3
"""Windows または WSL から、現在のコミットの標準 Unity 試験を一時プロジェクトで実行する。"""

import argparse
from datetime import datetime, timezone
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
CHECKS = ("EditMode", "Coverage", "PlayMode + performance")
TOOLS = ("scripts/check_unity_results.py", "scripts/check_coverage.py")


def windows_path(path: Path) -> str:
    if os.name == "nt":
        return str(path)
    return subprocess.check_output(["wslpath", "-w", str(path)], text=True).strip()


def windows_temp() -> Path:
    if os.name == "nt":
        return Path(tempfile.gettempdir())
    command = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; [IO.Path]::GetTempPath()"
    temp = subprocess.check_output(["powershell.exe", "-NoProfile", "-Command", command], encoding="utf-8-sig")
    return Path(subprocess.check_output(["wslpath", "-u", temp.strip()], text=True).strip())


def snapshot(root: Path, commit: str, stage: Path) -> str:
    # 2 回の Unity 実行中にブランチを切り替えても、検査スクリプトまで同一のコミットで固定する。
    archive = subprocess.check_output(["git", "archive", "--format=zip", commit,
                                       "Packages", "schema", "VLatProject", *TOOLS], cwd=root)
    with zipfile.ZipFile(io.BytesIO(archive)) as bundle:
        bundle.extractall(stage)
    version = (stage / "VLatProject/ProjectSettings/ProjectVersion.txt").read_text()
    match = re.search(r"^m_EditorVersion: (\d+\.\d+\.\d+f\d+)$", version, re.MULTILINE)
    if not match:
        raise ValueError("Unity Editor version missing")
    return match[1]


def save_report(folder: Path, report: dict) -> None:
    rows = report["checks"]
    report["status"] = ("PASS" if all(rows[k]["status"] == "PASS" for k in CHECKS)
                        else "FAIL" if any(row["status"] == "FAIL" for row in rows.values()) else "NOT RUN")
    lines = [f'# Local Unity · {report["status"]}', "", f'- Git `{report["commit"]}`',
             f'- Windows / Unity {report["unity"]} / D3D11', f'- UTC {report["started"]}',
             "", "| Check | Result | Details |", "|---|---|---|"]
    for name, row in rows.items():
        lines.append(f'| {name} | {row["status"]} | {row["detail"]} |')
    (folder / "report.md").write_text("\n".join(lines) + "\n", encoding="utf-8")
    (folder / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


def execute(stage: Path, folder: Path, report: dict, editor: Path) -> None:
    output = stage / "results"
    output.mkdir()
    for mode in ("EditMode", "PlayMode"):
        print(f"Running {mode}...", flush=True)
        log = output / (mode + ".log")
        xml = output / (mode + ".xml")
        coverage = output / "coverage"
        cmd = [str(editor), "-batchmode", "-force-d3d11", "-projectPath", windows_path(stage / "VLatProject"),
               "-logFile", windows_path(log), "-runTests", "-testPlatform", mode, "-testResults", windows_path(xml)]
        label = CHECKS[0] if mode == "EditMode" else CHECKS[2]
        checks = [(label, [TOOLS[0], mode, str(xml)])]
        if mode == "EditMode":
            coverage.mkdir()
            cmd += ["-enableCodeCoverage", "-debugCodeOptimization", "-coverageResultsPath", windows_path(coverage),
                    "-coverageOptions", "generateAdditionalReports;generateAdditionalMetrics;assemblyFilters:+VLat.Core"]
            checks.append(("Coverage", [TOOLS[1], str(coverage), "--require-package", "--minimum", "0.80"]))
        code = subprocess.run(cmd, cwd=stage, timeout=1800).returncode
        if not log.exists() or f"Initialize engine version: {report['unity']} (" not in log.read_text(errors="replace"):
            report["checks"][label] = {"status": "FAIL", "detail": "Could not verify Unity version"}
            save_report(folder, report)
            return
        for name, args in checks:
            result = subprocess.run([sys.executable, *args], cwd=stage, capture_output=True, text=True)
            ok = result.returncode == 0 and (name == "Coverage" or code == 0)
            detail = result.stdout.strip() if ok else f"Unity exit {code}, checker exit {result.returncode}"
            if not ok:
                (output / (name + ".txt")).write_text(result.stdout + result.stderr, encoding="utf-8")
            report["checks"][name] = {"status": "PASS" if ok else "FAIL", "detail": detail}
            print(name, report["checks"][name]["status"], detail, flush=True)
            save_report(folder, report)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--unity", default=os.environ.get("UNITY_EXECUTABLE"), help="Unity.exe path")
    args = parser.parse_args()
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    now = datetime.now(timezone.utc)
    folder = ROOT / "artifacts/unity-local" / (now.strftime("%Y%m%dT%H%M%S%fZ-") + commit[:10])
    folder.mkdir(parents=True)
    print(f"Local Unity: HEAD {commit} (uncommitted changes excluded)\nReport: {folder}", flush=True)
    report = {"commit": commit, "started": now.isoformat(), "unity": "unknown",
              "checks": {k: {"status": "NOT RUN", "detail": ""} for k in CHECKS}}
    save_report(folder, report)
    stage = None
    try:
        stage = Path(tempfile.mkdtemp(prefix="KdTest-", dir=windows_temp()))
        version = report["unity"] = snapshot(ROOT, commit, stage)
        base = Path(os.environ.get("ProgramFiles", "C:/Program Files")) if os.name == "nt" else Path("/mnt/c/Program Files")
        editor = Path(args.unity).resolve() if args.unity else base / "Unity/Hub/Editor" / version / "Editor/Unity.exe"
        if not editor.is_file():
            raise FileNotFoundError(f"Unity {version} missing. Specify --unity.")
        execute(stage, folder, report, editor)
        shutil.copytree(stage / "results", folder / "private")
        print("Cleaning temporary project...", flush=True)
        shutil.rmtree(stage)
    except (OSError, ValueError, subprocess.SubprocessError, zipfile.BadZipFile) as error:
        print(error, file=sys.stderr)
        if stage and stage.exists():
            print(f"Temporary project retained: {stage}", file=sys.stderr)
        report["checks"]["Runner"] = {"status": "FAIL", "detail": type(error).__name__}
    save_report(folder, report)
    print("Local Unity:", report["status"])
    return 0 if report["status"] == "PASS" else 1


if __name__ == "__main__":
    sys.exit(main())
