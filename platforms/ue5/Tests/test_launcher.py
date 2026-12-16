"""Exercise the local UE test launcher without an editor, GPU or avatar data."""

import contextlib
import io
import json
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import test_ue5 as launcher  # noqa: E402


class LauncherTests(unittest.TestCase):
    def test_require_requested_renderer_and_shader_model(self):
        for api, name, shader in [("d3d11", "D3D11", "PCD3D_SM5"), ("d3d12", "D3D12", "PCD3D_SM6"),
                                  ("vulkan", "Vulkan", "VULKAN_SM6")]:
            with self.subTest(api=api):
                device = f'LogCsvProfiler: Display: Metadata set : verbatimrhiname="{name}"'
                platform = f'LogCsvProfiler: Display: Metadata set : shaderplatform="{shader}"'
                with contextlib.redirect_stdout(io.StringIO()):
                    launcher.verify_rhi(device + "\n" + platform, api)
                for invalid in (device, platform, device + platform.replace(shader, "UNKNOWN"),
                                device.replace(name, "Null") + platform,
                                device + platform.replace(shader, "SF_VULKAN_SM6"),
                                device + platform + ' verbatimrhiname="Null"'):
                    with self.assertRaises(SystemExit):
                        launcher.verify_rhi(invalid, api)

    def test_editor_and_game_use_same_renderer(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            for name in ("Build/BatchFiles/Build.bat", "Binaries/Win64/UnrealEditor-Cmd.exe"):
                path = root / name
                path.parent.mkdir(parents=True)
                path.touch()
            configurations = [([], False, "d3d11"), (["--skin"], True, "d3d11"),
                              (["--rhi", "d3d11"], True, "d3d11"), (["--rhi", "d3d12"], True, "d3d12"),
                              (["--rhi", "both"], True, "d3d12"), (["--rhi", "vulkan"], True, "vulkan"),
                              (["--rhi", "all"], True, "vulkan")]
            for args, skin, rhi in configurations:
                argv = ["test_ue5.py", "--engine", folder, "--temp", folder, "--package", "--keep", *args]
                with (self.subTest(args=args), patch.object(sys, "argv", argv), patch.object(launcher, "windows", str),
                      patch.object(launcher.subprocess, "run"), patch.object(launcher, "run_editor") as editor,
                      patch.object(launcher, "run_game") as game, contextlib.redirect_stdout(io.StringIO())):
                    launcher.main()
                    self.assertEqual(editor.call_count, 2)
                    for call in editor.call_args_list:
                        self.assertEqual(call.args[2], skin)
                        self.assertEqual(call.kwargs["rhi"], rhi)
                    game.assert_called_once()
                    self.assertEqual(game.call_args.kwargs["rhi"], rhi)
                    others = {"both": ("d3d11",), "all": ("d3d12", "d3d11")}.get(args[-1] if args else "")
                    self.assertEqual(game.call_args.kwargs["compare"], others or ())
                    config = game.call_args.args[1].parent / "Config/DefaultEngine.ini"
                    data = config.read_text(encoding="utf-8")
                    default = "Vulkan" if rhi == "vulkan" else "DX" + rhi[-2:]
                    self.assertIn("DefaultGraphicsRHI=DefaultGraphicsRHI_" + default, data)
                    self.assertEqual("+D3D12TargetedShaderFormats=PCD3D_SM6" in data, rhi == "d3d12" or "all" in args)
                    self.assertEqual("+D3D11TargetedShaderFormats=PCD3D_SM5" in data, bool(others))
                    self.assertEqual("+VulkanTargetedShaderFormats=SF_VULKAN_SM6" in data, rhi == "vulkan")

    def test_invalid_input_flags_before_build(self):
        for args in (["--rhi", "unsupported"], ["--rhi", "both"], ["--rhi", "all"],
                     ["--pose-bone", "Head"], ["--import-normals"], ["--high-precision-weights"], ["--local-package"], ["--cycles", "2"],
                     ["--package", "--cycles", "1001"], ["--package", "--cycles", "0"],
                     ["--local", "a.fbx", "x.kdu", "--pose-bone", " "], ["--package", "--build-only"]):
            with (self.subTest(args=args), patch.object(sys, "argv", ["test_ue5.py", *args]),
                  contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as ex):
                launcher.main()
            self.assertEqual(ex.exception.code, 2)

    def test_compare_same_package_and_detect_missing_or_changed_frames(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            frames = [f"Kakudoll local cooked frame={i} changed_pixels={v}" for i, v in enumerate([6, 0, 0], 1)]
            for mode in ("same", "repeat", "changed", "missing"):
                def fake_run(arguments, **kwargs):
                    if "BuildCookRun" in arguments:
                        return
                    secondary = "-d3d11" in arguments
                    api = 'verbatimrhiname="D3D11" shaderplatform="PCD3D_SM5"' if secondary else (
                        'verbatimrhiname="D3D12" shaderplatform="PCD3D_SM6"')
                    rows = frames.copy()
                    if secondary:
                        if mode == "repeat":
                            rows[1] = rows[0]
                        if mode == "changed":
                            rows[0] = rows[0].replace("=6", "=7")
                        if mode == "missing":
                            rows.pop()
                    path = Path(next(x.split("=", 1)[1] for x in arguments if x.startswith("-abslog=")))
                    status = "Kakudoll cooked check PASS (local correction, hold and release)"
                    path.write_text("\n".join([api, *rows, status]), encoding="utf-8")
                    return SimpleNamespace(check_returncode=lambda: None)

                with (self.subTest(mode=mode), patch.object(launcher, "windows", str),
                      patch.object(launcher.subprocess, "run", side_effect=fake_run) as calls,
                      contextlib.redirect_stdout(io.StringIO())):
                    with self.assertRaises(SystemExit) if mode != "same" else contextlib.nullcontext():
                        launcher.run_game(root, root / "test.uproject", local=True, rhi="d3d12", compare=("d3d11",))
                    self.assertEqual(calls.call_count, 3)
                    self.assertEqual(calls.call_args_list[1].args[0][0], calls.call_args_list[2].args[0][0])

    def test_same_build_all_three_apis_and_failure_in_last_one(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            expected = ["-vulkan", "-d3d12", "-d3d11"]
            for mode in ("same", "different", "fallback", "no-override", "failed"):
                logs = []

                def fake_run(arguments, **kwargs):
                    if "BuildCookRun" in arguments:
                        return
                    api = expected[len(logs)]
                    self.assertIn(api, arguments)
                    metadata = {
                        "-vulkan": 'verbatimrhiname="Vulkan" shaderplatform="VULKAN_SM6"',
                        "-d3d12": 'verbatimrhiname="D3D12" shaderplatform="PCD3D_SM6"',
                        "-d3d11": 'verbatimrhiname="D3D11" shaderplatform="PCD3D_SM5"',
                    }
                    wrong = mode == "different" and api == "-d3d11"
                    device = "-d3d12" if mode == "fallback" and api == "-vulkan" else api
                    rows = [metadata[device], "Kakudoll cooked check PASS (all rendered frames)"]
                    if mode != "no-override" or api != "-d3d11":
                        rows.append("Kakudoll skin cache override PASS")
                    if mode == "failed" and api == "-d3d11":
                        rows.append("Kakudoll cooked check FAIL (component skin cache override)")
                    rows += [f"Kakudoll {view}frame={i} displacement={int(wrong and i == 20)}px"
                             for i in range(21) for view in ("", "capture ")]
                    path = Path(next(x.split("=", 1)[1] for x in arguments if x.startswith("-abslog=")))
                    path.write_text("\n".join(rows), encoding="utf-8")
                    logs.append(path)
                    return SimpleNamespace(check_returncode=lambda: None)

                with (self.subTest(mode=mode), patch.object(launcher, "windows", str),
                      patch.object(launcher.subprocess, "run", side_effect=fake_run) as calls,
                      contextlib.redirect_stdout(io.StringIO())):
                    with self.assertRaises(SystemExit) if mode != "same" else contextlib.nullcontext():
                        launcher.run_game(root, root / "app.uproject", rhi="vulkan", compare=("d3d12", "d3d11"))
                    self.assertEqual(len(logs), 1 if mode == "fallback" else 3)
                    self.assertEqual(len(set(logs)), len(logs))
                    self.assertEqual(calls.call_count, 1 + len(logs))
                    self.assertEqual(len({c.args[0][0] for c in calls.call_args_list[1:]}), 1)

    def test_repeated_cycles_must_have_identical_measurements(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            for mode in ("same", "drift", "short"):
                def fake_run(arguments, **kwargs):
                    self.assertIn("-KakudollCycles=2", arguments)
                    path = Path(next(x.split("=", 1)[1] for x in arguments if x.startswith("-abslog=")))
                    rows = ['verbatimrhiname="D3D11" shaderplatform="PCD3D_SM5"',
                            "Kakudoll skin cache override PASS", "Kakudoll cooked check PASS (all rendered frames)"]
                    for i in range(21 if mode == "short" else 42):
                        shift = i % 21 + int(i == 40 and mode == "drift")
                        for view in ("", "capture "):
                            rows.append(f"Kakudoll {view}frame={i} displacement={shift}px")
                    path.write_text("\n".join(rows), encoding="utf-8")
                    return SimpleNamespace(check_returncode=lambda: None)

                with (self.subTest(mode=mode), patch.object(launcher, "windows", str),
                      patch.object(launcher.subprocess, "run", side_effect=fake_run),
                      contextlib.redirect_stdout(io.StringIO())):
                    with self.assertRaises(SystemExit) if mode != "same" else contextlib.nullcontext():
                        self.assertEqual(len(launcher.run_staged(root, False, "d3d11", cycles=2)), 84)

    def test_mesh_settings_verified_on_save_and_reload(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            result = {"tests": [{"fullTestPath": "Kakudoll.Editor.Transfer", "state": "Success", "errors": []}],
                      "failed": 0, "notRun": 0, "inProcess": 0}
            for reload in (False, True):
                mode = "reload" if reload else "save"
                report = root / ("ReportLocal1Reload" if reload else "ReportLocal1")
                report.mkdir()
                (report / "index.json").write_text(json.dumps(result), encoding="utf-8")
                flags = ["-KakudollImportNormals", "-KakudollLocalReload" if reload else "-KakudollLocalSave"]
                flags.append("-KakudollPreciseWeights")
                for settings, bits in (([], [16]), ([1], [16]), ([0, 1], [16]), ([0], []), ([0], [8]), ([0], [16])):
                    rows = ['verbatimrhiname="D3D11" shaderplatform="PCD3D_SM5"',
                            "Kakudoll local normals LOD0 recompute=0",  # unrelated check before the import
                            "Kakudoll local check start", "Kakudoll local skin vertices=8"]
                    rows.extend(f"Kakudoll local normals LOD0 recompute={v}" for v in settings)
                    rows.extend(f"Kakudoll local skin weight bits={v}" for v in bits)
                    rows.append(f"Kakudoll local check PASS mode={mode}")
                    report.with_suffix(".log").write_text("\n".join(rows), encoding="utf-8")
                    with (self.subTest(mode=mode, settings=settings, bits=bits), patch.object(launcher, "windows", str),
                          patch.object(launcher.subprocess, "run"), contextlib.redirect_stdout(io.StringIO())):
                        with contextlib.nullcontext() if settings == [0] and bits == [16] else self.assertRaises(SystemExit):
                            launcher.run_editor("editor", root / "app.uproject", True, reload, 1, flags)

    def test_local_files_are_removed_even_on_failure(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            fbx, kdu = root / "local.fbx", root / "local.kdu"
            fbx.write_bytes(b"fbx")
            kdu.write_bytes(b"kdu")
            for packaged, fail_at in ((False, "editor"), (True, "editor"), (True, "game"), (True, None)):
                args = SimpleNamespace(local=[(fbx, kdu)], pose_bone="頭 Head", rhi="d3d12", skin=True, compare=("d3d11",),
                                       local_package=packaged, engine=root, detect_mesh_axes=True,
                                       allow_extra_vertices=True, test_materials=True, import_normals=True,
                                       high_precision_weights=True)
                calls = []

                def check(stage, path, rhi):
                    inputs = path.parent / "KakudollLocalInput"
                    calls.append(stage)
                    self.assertEqual(rhi, "d3d12")
                    self.assertEqual((inputs / "pose-bone.txt").read_text(encoding="utf-8-sig"), "頭 Head")
                    self.assertEqual((inputs / "model.fbx").read_bytes(), b"fbx")
                    self.assertEqual((inputs / "input.kdu").read_bytes(), b"kdu")
                    if stage == fail_at:
                        raise RuntimeError("simulated failure")

                def editor(exe, project, skin, **kwargs):
                    self.assertTrue(skin)
                    self.assertIn("-KakudollImportNormals", kwargs["options"])
                    self.assertIn("-KakudollPreciseWeights", kwargs["options"])
                    check("reload" if kwargs.get("reload_assets") else "editor", project, kwargs["rhi"])

                def game(engine, project, **kwargs):
                    self.assertTrue(kwargs["local"])
                    self.assertTrue(kwargs["compare"])
                    check("game", project, kwargs["rhi"])

                with (self.subTest(packaged=packaged, failure=fail_at),
                      patch.object(launcher, "copy_test_host", lambda project, path: path / project.name),
                      patch.object(launcher, "run_editor", editor), patch.object(launcher, "run_game", game)):
                    with self.assertRaisesRegex(RuntimeError, "simulated") if fail_at else contextlib.nullcontext():
                        launcher.run_local_inputs(None, root / "test.uproject", args)
                    self.assertEqual(calls, ["editor"] if fail_at == "editor" else ["editor", "reload", "game"])
                    self.assertEqual(set(root.iterdir()), {fbx, kdu})
                    self.assertEqual(fbx.read_bytes(), b"fbx")
                    self.assertEqual(kdu.read_bytes(), b"kdu")
