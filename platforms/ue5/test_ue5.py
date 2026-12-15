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


def run_editor(editor, project, skin, reload_assets):
    root = project.parent
    report = root / ("ReportReload" if reload_assets else "Report")
    rendering = ["-d3d11", "-RenderOffscreen", "-KakudollVerifySkin"] if skin else ["-nullrhi"]
    required = {"Kakudoll.Editor.Mesh"}
    if not reload_assets:
        required.update({"Kakudoll.Runtime.Grid", "Kakudoll.Runtime.HeadFrame", "Kakudoll.Editor.Transfer",
                         "Kakudoll.Editor.LevelsOfDetail"})
    flag = "-KakudollReloadCheck" if reload_assets else "-KakudollSaveCheck"
    selector = "Kakudoll.Editor.Mesh" if reload_assets else "Kakudoll"
    # UE 5.8 smoke tests compare localized messages with English literals.
    # Change only this process's UI language. Keep every startup check enabled.
    log = root / (report.name + ".log")
    subprocess.run([str(editor), windows(project), "-unattended", "-language=en", *rendering, "-nosplash",
                    "-nop4", "-nosound", "-NoLiveCoding", "-KakudollVerifyTransfer", "-stdout", flag,
                    "-LogCmds=LogAutomationTest Log", "-abslog=" + windows(log),
                    f"-ExecCmds=Automation RunTests {selector};Quit", "-TestExit=Automation Test Queue Empty",
                    "-ReportExportPath=" + windows(report)], cwd=root, check=True, timeout=900)
    result = json.loads((report / "index.json").read_text(encoding="utf-8-sig"))
    if "LogAutomationTest: Error:" in log.read_text(encoding="utf-8-sig", errors="replace"):
        raise SystemExit(f"Automation error. See {log}")
    passed = {test["fullTestPath"] for test in result["tests"] if test["state"] == "Success" and not test["errors"]}
    if not required <= passed or result["failed"] or result["notRun"] or result["inProcess"]:
        raise SystemExit(f"Missing or failing tests. See {report}")
    print(f"PASS {result['succeeded']} Kakudoll tests ({'reload' if reload_assets else 'save'})", flush=True)


def run_game(engine, project):
    """Cook the saved assets, stage Win64 Development and check a rendered frame sequence."""
    root = project.parent
    subprocess.run(["cmd.exe", "/d", "/c", "RunUAT.bat", "BuildCookRun",
                    "-project=" + windows(project), "-noP4", "-noCompileEditor", "-skipbuild",
                    "-platform=Win64", "-clientconfig=Development", "-cook", "-map=/Engine/Maps/Entry",
                    "-stage", "-pak", "-unattended", "-utf8output"],
                   cwd=engine / "Build/BatchFiles", check=True, timeout=3600)
    game = root / "Saved/StagedBuilds/Windows/KakudollCheck/Binaries/Win64/KakudollCheck.exe"
    log = root / "CookedCheck.log"
    subprocess.run([str(game), "-KakudollCheckRuntime", "-abslog=" + windows(log), "-language=en",
                    "-windowed", "-ResX=480", "-ResY=360", "-d3d11", "-RenderOffscreen", "-nosound",
                    "-nosplash", "-unattended", "-stdout"], cwd=game.parent, check=True, timeout=180)
    text = log.read_text(encoding="utf-8-sig", errors="replace")
    if "Kakudoll cooked check PASS" not in text or text.count("Kakudoll frame=") != 21:
        raise SystemExit(f"Missing rendered checks. See {log}")
    print("PASS Win64 staged game", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    base = Path(os.environ.get("ProgramFiles", "/mnt/c/Program Files"))
    parser.add_argument("--engine", type=Path, default=base / "Epic Games/UE_5.8/Engine")
    parser.add_argument("--temp", type=Path, help="parent directory on a Windows drive")
    parser.add_argument("--game", action="store_true", help="also compile the non-editor target")
    parser.add_argument("--package", action="store_true", help="also cook, stage and run the Win64 game with D3D11")
    parser.add_argument("--skin", action="store_true", help="use D3D11 to verify CPU-skinned vertex positions")
    parser.add_argument("--build-only", action="store_true")
    parser.add_argument("--keep", action="store_true", help="keep the project and report on success")
    args = parser.parse_args()
    if args.package and args.build_only:
        parser.error("--package requires the editor tests, remove --build-only")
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
    if args.game or args.package:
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
    run_editor(editor, project, args.skin, False)
    run_editor(editor, project, args.skin, True)
    if args.package:
        run_game(args.engine.resolve(), project)
    if not args.keep:
        shutil.rmtree(root)


if __name__ == "__main__":
    main()
