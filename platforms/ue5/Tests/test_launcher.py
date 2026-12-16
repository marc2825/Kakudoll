"""Exercise the local UE test launcher without an editor, GPU or avatar data."""

import contextlib
import io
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
        for api, sm in [("d3d11", "SM5"), ("d3d12", "SM6")]:
            with self.subTest(api=api):
                device = f'LogCsvProfiler: Display: Metadata set : verbatimrhiname="{api.upper()}"'
                platform = f'LogCsvProfiler: Display: Metadata set : shaderplatform="PCD3D_{sm}"'
                with contextlib.redirect_stdout(io.StringIO()):
                    launcher.verify_rhi(device + "\n" + platform, api)
                for invalid in (device, platform, device + platform.replace(sm, "UNKNOWN"),
                                device.replace(api.upper(), "Null") + platform):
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
                              (["--rhi", "both"], True, "d3d12")]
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
                    self.assertEqual(game.call_args.kwargs["compare"], "both" in args)
                    config = game.call_args.args[1].parent / "Config/DefaultEngine.ini"
                    data = config.read_text(encoding="utf-8")
                    self.assertIn("DefaultGraphicsRHI_DX" + rhi[-2:], data)
                    self.assertEqual("PCD3D_SM6" in data, rhi == "d3d12")
                    self.assertEqual("PCD3D_SM5" in data, "both" in args)

    def test_invalid_input_flags_before_build(self):
        for args in (["--rhi", "unsupported"], ["--rhi", "both"], ["--pose-bone", "Head"], ["--local-package"],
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
                        launcher.run_game(root, root / "test.uproject", local=True, rhi="d3d12", compare=True)
                    self.assertEqual(calls.call_count, 3)
                    self.assertEqual(calls.call_args_list[1].args[0][0], calls.call_args_list[2].args[0][0])

    def test_local_files_are_removed_even_on_failure(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            fbx, kdu = root / "local.fbx", root / "local.kdu"
            fbx.write_bytes(b"fbx")
            kdu.write_bytes(b"kdu")
            for packaged, fail_at in ((False, "editor"), (True, "editor"), (True, "game"), (True, None)):
                args = SimpleNamespace(local=[(fbx, kdu)], pose_bone="頭 Head", rhi="d3d12", skin=True, compare=True,
                                       local_package=packaged, engine=root, detect_mesh_axes=True,
                                       allow_extra_vertices=True, test_materials=True)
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
