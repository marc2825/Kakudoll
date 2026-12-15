"""Build an isolated Win64 host and run Kakudoll automation tests (Windows or WSL)."""

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile


def windows(path):
    if os.name == "nt":
        return str(path)
    return subprocess.check_output(["wslpath", "-w", str(path)], text=True).strip()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    base = Path(os.environ.get("ProgramFiles", "/mnt/c/Program Files"))
    parser.add_argument("--engine", type=Path, default=base / "Epic Games/UE_5.8/Engine")
    parser.add_argument("--temp", type=Path, help="parent directory on a Windows drive")
    parser.add_argument("--game", action="store_true", help="also compile the non-editor target")
    parser.add_argument("--skin", action="store_true", help="use D3D11 to verify CPU-skinned vertex positions")
    parser.add_argument("--build-only", action="store_true")
    parser.add_argument("--keep", action="store_true", help="keep the project and report on success")
    args = parser.parse_args()
    build = args.engine.resolve() / "Build/BatchFiles/Build.bat"
    editor = args.engine.resolve() / "Binaries/Win64/UnrealEditor-Cmd.exe"
    if not build.is_file() or not editor.is_file():
        parser.error("pass --engine pointing to the UE 5.8 Engine directory")
    if os.name != "nt" and not args.temp:
        parser.error("pass --temp on a Windows drive when running from WSL")
    root = Path(tempfile.mkdtemp(prefix="KdUE-", dir=args.temp)).resolve()
    print(f"Test project in {root}", flush=True)
    src = Path(__file__).resolve().parent
    project = root / "KakudollCheck.uproject"
    (root / "Content").mkdir()
    shutil.copyfile(src / "Host" / project.name, project)
    for folder in ("Source", "Config"):
        shutil.copytree(src / "Host" / folder, root / folder)
    plugin = root / "Plugins/Kakudoll"
    shutil.copytree(src / "Kakudoll/Source", plugin / "Source")
    shutil.copyfile(src / "Kakudoll/Kakudoll.uplugin", plugin / "Kakudoll.uplugin")
    targets = ["KakudollCheckEditor"]
    if args.game:
        targets.append("KakudollCheck")
    for target in targets:
        subprocess.run(["cmd.exe", "/d", "/c", "Build.bat", target, "Win64", "Development",
                        "-Project=" + windows(project), "-WaitMutex", "-NoHotReloadFromIDE",
                        "-MaxParallelActions=4"], cwd=build.parent, check=True)
    if args.build_only:
        if not args.keep:
            shutil.rmtree(root)
        return
    subprocess.run(["dotnet", "run", "--project", str(src / "Fixture"), "--",
                    str(root / "KakudollFixture")], cwd=src, check=True)
    report = root / "Report"
    rendering = ["-d3d11", "-RenderOffscreen", "-KakudollVerifySkin"] if args.skin else ["-nullrhi"]
    subprocess.run([str(editor), windows(project), "-unattended", *rendering, "-nosplash",
                    "-nop4", "-nosound", "-NoLiveCoding", "-KakudollVerifyTransfer", "-stdout",
                    "-ExecCmds=Automation RunTests Kakudoll;Quit", "-TestExit=Automation Test Queue Empty",
                    "-ReportExportPath=" + windows(report)], cwd=root, check=True, timeout=900)
    result = json.loads((report / "index.json").read_text(encoding="utf-8-sig"))
    required = {"Kakudoll.Runtime.Grid", "Kakudoll.Runtime.HeadFrame", "Kakudoll.Editor.Transfer",
                "Kakudoll.Editor.Mesh"}
    passed = {test["fullTestPath"] for test in result["tests"] if test["state"] == "Success"}
    if not required <= passed or result["failed"] or result["notRun"] or result["inProcess"]:
        raise SystemExit(f"Missing or failing tests. See {report}")
    print(f"PASS {result['succeeded']} Kakudoll tests")
    if not args.keep:
        shutil.rmtree(root)


if __name__ == "__main__":
    main()
