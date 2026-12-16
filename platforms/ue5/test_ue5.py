"""Build an isolated Win64 host and run Kakudoll automation tests (Windows or WSL)."""

import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
from typing import NamedTuple


def windows(path):
    if os.name == "nt":
        return str(path)
    return subprocess.check_output(["wslpath", "-w", str(path)], text=True).strip()


class Renderer(NamedTuple):
    setting: str
    name: str
    shader_format: str

    @property
    def platform(self):
        # UE records Vulkan's cooked SF_VULKAN_SM6 as VULKAN_SM6 at runtime.
        return self.shader_format.removeprefix("SF_")


RENDERERS = {
    "d3d11": Renderer("DX11", "D3D11", "PCD3D_SM5"),
    "d3d12": Renderer("DX12", "D3D12", "PCD3D_SM6"),
    "vulkan": Renderer("Vulkan", "Vulkan", "SF_VULKAN_SM6"),
}
COMPARISONS = {"both": ("d3d12", "d3d11"), "all": ("vulkan", "d3d12", "d3d11")}


def configure_renderers(config, primary, others):
    # Only touch the disposable host, leaving the default DX11-only setup as it was.
    if primary == "d3d11" and not others:
        return
    settings = config.read_text(encoding="utf-8")
    default = "DefaultGraphicsRHI=DefaultGraphicsRHI_DX11"
    if settings.count(default) != 1:
        raise SystemExit("Unexpected renderer configuration in the test host")
    lines = ["DefaultGraphicsRHI=DefaultGraphicsRHI_" + RENDERERS[primary].setting]
    for rhi in (primary, *others):
        _, name, shader = RENDERERS[rhi]
        lines.extend([f"!{name}TargetedShaderFormats=ClearArray", f"+{name}TargetedShaderFormats={shader}"])
    config.write_text(settings.replace(default, "\n".join(lines)), encoding="utf-8")


def verify_rhi(text, rhi):
    expected = RENDERERS[rhi]
    devices = set(re.findall(r'\bverbatimrhiname="([^"]*)"', text))
    platforms = set(re.findall(r'\bshaderplatform="([^"]*)"', text))
    if devices != {expected.name} or platforms != {expected.platform}:
        raise SystemExit(f"Expected {expected.name} / {expected.platform}. Check the device and shader formats.")
    print(f"PASS renderer {expected.name} / {expected.platform}", flush=True)


def run_editor(editor, project, skin, reload_assets=False, local_index=0, options=(), rhi="d3d11"):
    root = project.parent
    report = root / ("ReportReload" if reload_assets else "Report")
    rendering = ["-" + rhi, "-RenderOffscreen", "-KakudollVerifySkin"] if skin else ["-nullrhi"]
    if local_index:
        report = root / (f"ReportLocal{local_index}" + ("Reload" if reload_assets else ""))
        stage, selector, flag = f"local {local_index}", "Kakudoll.Editor.Transfer", "-KakudollVerifyLocal"
        if reload_assets:
            stage += " reload"
        required = {selector}
    elif reload_assets:
        stage, selector, flag = "reload", "Kakudoll.Editor.Mesh", "-KakudollReloadCheck"
        required = {selector}
    else:
        stage, selector, flag = "save", "Kakudoll", "-KakudollSaveCheck"
        required = {"Kakudoll.Editor.Mesh", "Kakudoll.Runtime.Grid", "Kakudoll.Runtime.HeadFrame",
                    "Kakudoll.Editor.Transfer", "Kakudoll.Editor.LevelsOfDetail", "Kakudoll.Editor.Parts",
                    "Kakudoll.Editor.Materials"}
    # UE 5.8 smoke tests compare localized messages with English literals.
    # Change only this process's UI language. Keep every startup check enabled.
    log = root / (report.name + ".log")
    subprocess.run([str(editor), windows(project), "-unattended", "-language=en", *rendering, "-nosplash",
                    "-nop4", "-nosound", "-NoLiveCoding", "-KakudollVerifyTransfer", "-stdout", flag, *options,
                    "-NoAnalytics", "-NoSendAnalytics",
                    "-LogCmds=LogAutomationTest Log", "-abslog=" + windows(log),
                    f"-ExecCmds=Automation RunTests {selector};Quit", "-TestExit=Automation Test Queue Empty",
                    "-ReportExportPath=" + windows(report)], cwd=root, check=True,
                   timeout=3600 if rhi == "vulkan" else 900,  # Cold Vulkan shader compilation can take minutes.
                   stdout=subprocess.DEVNULL if local_index else None)
    result = json.loads((report / "index.json").read_text(encoding="utf-8-sig"))
    text = log.read_text(encoding="utf-8-sig", errors="replace")
    if "LogAutomationTest: Error:" in text or "LoadErrors:" in text:
        raise SystemExit(f"Automation or asset load error. See {log}")
    if skin:
        verify_rhi(text, rhi)
    passed = {test["fullTestPath"] for test in result["tests"] if test["state"] == "Success" and not test["errors"]}
    if not required <= passed or result["failed"] or result["notRun"] or result["inProcess"]:
        raise SystemExit(f"Missing or failing tests. See {report}")
    if local_index:
        # Exclude the synthetic orientation test that ran before the FBX import.
        text = text.partition("Kakudoll local check start")[2]
        mode = "reload" if reload_assets else "save" if "-KakudollLocalSave" in options else "memory"
        if (not any("Kakudoll local check PASS" in line and "mode=" + mode in line for line in text.splitlines())
                or (skin and "Kakudoll local skin vertices=" not in text)
                or ((root / "KakudollLocalInput/pose-bone.txt").exists() and "Kakudoll local pose samples=3" not in text)
                or ("-KakudollImportNormals" in options and
                    re.findall(r"Kakudoll local normals LOD0 recompute=(\d+)", text) != ["0"])
                or ("-KakudollPreciseWeights" in options and
                    re.findall(r"Kakudoll local skin weight bits=(\d+)", text) != ["16"])
                or ("-KakudollTestMaterials" in options and "Kakudoll local fitted slots=" not in text)
                or ("-KakudollDetectAxes" in options and ".kdu to UE mesh axes" not in text)):
            raise SystemExit(f"Missing local mesh checks. See {log}")
        for line in text.splitlines():
            if "Kakudoll local " in line or ".kdu to UE mesh axes" in line:
                print(line, flush=True)
    print(f"PASS {len(passed)} Kakudoll tests ({stage})", flush=True)


def copy_test_host(project, root):
    """Copy only the built host and test fixtures. Each private package gets empty Content and Saved."""
    (root / "Content").mkdir()
    result = root / project.name
    shutil.copyfile(project, result)
    for folder in ("Config", "Source", "Binaries", "KakudollFixture", "Plugins/Kakudoll/Source",
                   "Plugins/Kakudoll/Binaries"):
        shutil.copytree(project.parent / folder, root / folder)
    plugin = Path("Plugins/Kakudoll/Kakudoll.uplugin")
    shutil.copyfile(project.parent / plugin, root / plugin)
    return result


def copy_input(folder, fbx, kdu, bone):
    shutil.copyfile(fbx, folder / "model.fbx")
    shutil.copyfile(kdu, folder / "input.kdu")
    if bone:
        (folder / "pose-bone.txt").write_text(bone, encoding="utf-8-sig")


def run_local_inputs(editor, project, args):
    """By default the imported data stays in memory. Staging requires a separate disposable host."""
    flags = []
    if args.detect_mesh_axes:
        flags.append("-KakudollDetectAxes")
    if args.allow_extra_vertices:
        flags.append("-KakudollAllowExtra")
    if args.test_materials:
        flags.append("-KakudollTestMaterials")
    if args.import_normals:
        flags.append("-KakudollImportNormals")
    if args.high_precision_weights:
        flags.append("-KakudollPreciseWeights")
    folder = project.parent / "KakudollLocalInput"
    for index, (fbx, kdu) in enumerate(args.local, 1):
        if args.local_package:
            with tempfile.TemporaryDirectory(prefix="KdLocal-", dir=project.parent.parent) as tmp:
                host = copy_test_host(project, Path(tmp))
                inputs = host.parent / "KakudollLocalInput"
                inputs.mkdir()
                (inputs / "disposable").touch()
                copy_input(inputs, fbx, kdu, args.pose_bone)
                run_editor(editor, host, True, local_index=index, options=[*flags, "-KakudollLocalSave"], rhi=args.rhi)
                run_editor(editor, host, True, reload_assets=True, local_index=index,
                           options=[*flags, "-KakudollLocalReload"], rhi=args.rhi)
                run_game(args.engine.resolve(), host, local=True, rhi=args.rhi, compare=args.compare)
            continue
        folder.mkdir()
        try:
            copy_input(folder, fbx, kdu, args.pose_bone)
            run_editor(editor, project, args.skin, local_index=index, options=flags, rhi=args.rhi)
        finally:
            shutil.rmtree(folder)


def run_game(engine, project, local=False, rhi="d3d11", compare=(), cycles=1):
    """Cook the saved assets, stage Win64 Development and check a rendered frame sequence."""
    root = project.parent
    output = subprocess.DEVNULL if local else None
    subprocess.run(["cmd.exe", "/d", "/c", "RunUAT.bat", "BuildCookRun",
                    "-project=" + windows(project), "-noP4", "-noCompileEditor", "-skipbuild",
                    "-platform=Win64", "-clientconfig=Development", "-cook", "-map=/Engine/Maps/Entry",
                    "-stage", "-pak", "-unattended", "-utf8output"],
                   cwd=engine / "Build/BatchFiles", check=True, timeout=3600, stdout=output)
    first = run_staged(root, local, rhi, cycles=cycles)
    for other in compare:
        second = run_staged(root, local, other, secondary=True, cycles=cycles)
        for a, b in zip(first, second, strict=True):
            if a != b:
                raise SystemExit(f"Different rendered measurements\n{rhi} {a}\n{other} {b}")
        print(f"PASS {rhi} vs {other} on one package ({len(first)} measurements)", flush=True)


def run_staged(root, local, rhi, secondary=False, cycles=1):
    game = root / "Saved/StagedBuilds/Windows/KakudollCheck/Binaries/Win64/KakudollCheck.exe"
    log = root / (f"CookedCheck{RENDERERS[rhi].name}.log" if secondary else "CookedCheck.log")
    flags = ["-KakudollCheckLocal"] if local else [f"-KakudollCycles={cycles}"]
    result = subprocess.run([str(game), "-KakudollCheckRuntime", "-abslog=" + windows(log), "-language=en",
                             "-windowed", "-ResX=480", "-ResY=360", "-" + rhi, "-RenderOffscreen", "-nosound",
                             "-nosplash", "-unattended", "-stdout", "-NoAnalytics", "-NoSendAnalytics", *flags],
                            cwd=game.parent, stdout=subprocess.DEVNULL if local or secondary else None,
                            timeout=180 + 5 * (cycles - 1))
    text = log.read_text(encoding="utf-8-sig", errors="replace")
    verify_rhi(text, rhi)
    if local and not secondary:
        for line in text.splitlines():
            if "Kakudoll local cooked frame=" in line or "Kakudoll cooked check " in line:
                print(line, flush=True)
    result.check_returncode()
    labels = ["local cooked "] if local else ["", "capture "]
    frames = range(1, 4) if local else range(21 * cycles)
    expected = [(label, str(i)) for i in frames for label in labels]
    records = re.findall(r"Kakudoll ((?:capture |local cooked )?)frame=(\d+) ([^\r\n]+)", text)
    status = "local correction, hold and release" if local else "all rendered frames"
    if (not local and text.count("Kakudoll skin cache override PASS") != 1) or "Kakudoll cooked check FAIL" in text:
        raise SystemExit(f"Missing skin cache check or failed rendering. See {log}")
    if (f"Kakudoll cooked check PASS ({status})" not in text or
            [(label, frame) for label, frame, _ in records] != expected):
        raise SystemExit(f"Missing rendered checks. See {log}")
    if not local and cycles > 1:
        per_cycle = 21 * len(labels)
        for i in range(per_cycle, len(records)):
            if records[i][2] != records[i % per_cycle][2]:
                raise SystemExit(f"Rendered measurements changed across cycles: {records[i % per_cycle]} vs {records[i]}")
        print(f"PASS {rhi} {cycles} cycles ({len(records)} measurements)", flush=True)
    if not secondary:
        print("PASS Win64 staged local game" if local else "PASS Win64 staged game", flush=True)
    return records


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    base = Path(os.environ.get("ProgramFiles", "/mnt/c/Program Files"))
    parser.add_argument("--engine", type=Path, default=base / "Epic Games/UE_5.8/Engine")
    parser.add_argument("--temp", type=Path, help="parent directory on a Windows drive")
    parser.add_argument("--game", action="store_true", help="also compile the non-editor target")
    parser.add_argument("--package", action="store_true", help="also cook, stage and run the Win64 game")
    parser.add_argument("--cycles", type=int, default=1, help="repeat the synthetic --package sequence 1 to 1000 times")
    parser.add_argument("--skin", action="store_true", help="verify CPU-skinned vertex positions with rendering active")
    parser.add_argument("--rhi", choices=[*RENDERERS, *COMPARISONS],
                        help="enable --skin with D3D11, D3D12 or Vulkan, or compare both D3D modes or all three")
    parser.add_argument("--local", nargs=2, type=Path, action="append", default=[], metavar=("FBX", "KDU"),
                        help="test a local FBX and .kdu pair in memory by default (repeatable)")
    parser.add_argument("--local-package", action="store_true",
                        help="save, reload, cook and render each --local pair in a separate temporary project")
    parser.add_argument("--detect-mesh-axes", action="store_true", help="detect signed axis order for --local")
    parser.add_argument("--allow-extra-vertices", action="store_true", help="allow additional FBX vertices for --local")
    parser.add_argument("--test-materials", action="store_true",
                        help="compare a known --local match against fitting its affected material slots")
    parser.add_argument("--import-normals", action="store_true", help="use FBX normals for --local and verify LOD 0 settings")
    parser.add_argument("--high-precision-weights", action="store_true",
                        help="use and verify 16-bit LOD 0 skin weights on the disposable --local mesh")
    parser.add_argument("--pose-bone", help="pose this bone in each --local mesh and compare the skinned results")
    parser.add_argument("--build-only", action="store_true")
    parser.add_argument("--keep", action="store_true", help="keep the project and report on success")
    args = parser.parse_args()
    if args.pose_bone is not None and (not args.local or not args.pose_bone.strip() or
                                       any(c in args.pose_bone for c in "\r\n\0")):
        parser.error("--pose-bone requires --local FBX KDU and a bone name")
    args.skin = args.skin or bool(args.rhi or args.pose_bone)
    args.rhi = args.rhi or "d3d11"
    renderers = COMPARISONS.get(args.rhi, (args.rhi,))
    if len(renderers) > 1 and not (args.package or args.local_package):
        parser.error(f"--rhi {args.rhi} requires --package or --local-package")
    args.rhi, args.compare = renderers[0], renderers[1:]
    if not 1 <= args.cycles <= 1000 or (args.cycles != 1 and not args.package):
        parser.error("--cycles requires --package and a number from 1 to 1000")
    if args.local_package and not args.local:
        parser.error("--local-package requires --local FBX KDU")
    if (args.package or args.local_package) and args.build_only:
        parser.error("packaging requires the editor tests, remove --build-only")
    if args.local and args.build_only:
        parser.error("--local requires the editor tests, remove --build-only")
    if not args.local and (args.detect_mesh_axes or args.allow_extra_vertices or args.test_materials
                           or args.import_normals or args.high_precision_weights):
        parser.error("mesh import options and material checks require --local FBX KDU")
    for fbx, kdu in args.local:
        if (not fbx.is_file() or fbx.suffix.lower() != ".fbx" or
                not kdu.is_file() or kdu.suffix.lower() != ".kdu"):
            parser.error("--local needs a readable FBX and .kdu pair in this order")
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
    configure_renderers(root / "Config/DefaultEngine.ini", args.rhi, args.compare)
    plugin = root / "Plugins/Kakudoll"
    shutil.copytree(src / "Kakudoll/Source", plugin / "Source")
    shutil.copyfile(src / "Kakudoll/Kakudoll.uplugin", plugin / "Kakudoll.uplugin")
    targets = ["KakudollCheckEditor"]
    if args.game or args.package or args.local_package:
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
    run_editor(editor, project, args.skin, False, rhi=args.rhi)
    run_editor(editor, project, args.skin, True, rhi=args.rhi)
    if args.package:
        run_game(args.engine.resolve(), project, rhi=args.rhi, compare=args.compare, cycles=args.cycles)
    run_local_inputs(editor, project, args)
    if not args.keep:
        shutil.rmtree(root)


if __name__ == "__main__":
    main()
