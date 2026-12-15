"""Unity を起動せず、ローカル検証の分離、判定、記録を確かめる。"""

import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import run_local_unity as runner  # noqa: E402


class LocalUnityTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.out = self.root / "reports"
        self.out.mkdir()
        self.report = {"commit": "a" * 40, "started": "2026-12-15", "unity": "2022.3.62f3",
                       "checks": {k: {"status": "NOT RUN", "detail": ""} for k in runner.CHECKS}}

    def test_snapshot_excludes_local_edits_and_untracked_files(self):
        repo = self.root / "repo"
        repo.mkdir()

        def git(*args):
            return subprocess.check_output(["git", *args], cwd=repo, text=True).strip()

        git("init", "-q")
        version = "VLatProject/ProjectSettings/ProjectVersion.txt"
        for name in ("Packages/file", "schema/file", version, *runner.TOOLS):
            path = repo / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("m_EditorVersion: 2022.3.62f3\n" if name == version else "committed")
        git("add", ".")
        tree = git("write-tree")
        (repo / "Packages/file").write_text("uncommitted")
        (repo / "Packages/private").write_text("local")
        self.assertEqual(runner.snapshot(repo, tree, self.out), "2022.3.62f3")
        self.assertEqual((self.out / "Packages/file").read_text(), "committed")
        self.assertFalse((self.out / "Packages/private").exists())

    def simulate(self, *, editor_exit=0, failed_check=None, version="2022.3.62f3"):
        def run(cmd, **kwargs):
            if "-testPlatform" in cmd:
                log = Path(cmd[cmd.index("-logFile") + 1])
                log.write_text(f"Initialize engine version: {version} (revision)")
                return subprocess.CompletedProcess(cmd, editor_exit)
            return subprocess.CompletedProcess(cmd, int(failed_check in cmd), "result", "")

        with patch.object(runner, "windows_path", str), patch.object(runner.subprocess, "run", run), patch("builtins.print"):
            runner.execute(self.root, self.out, self.report, Path("Unity.exe"))
        return json.loads((self.out / "report.json").read_text())

    def test_pass_requires_all_three_checks(self):
        runner.save_report(self.out, self.report)
        self.assertEqual(self.report["status"], "NOT RUN")
        saved = self.simulate()
        self.assertEqual(saved["status"], "PASS")
        self.assertIn(saved["commit"], (self.out / "report.md").read_text(encoding="utf-8"))

    def test_exit_code_overrides_passing_xml(self):
        self.assertEqual(self.simulate(editor_exit=1)["status"], "FAIL")

    def test_coverage_failure_does_not_hide_playmode(self):
        saved = self.simulate(failed_check=runner.TOOLS[1])
        self.assertEqual(saved["status"], "FAIL")
        self.assertEqual(saved["checks"]["PlayMode + performance"]["status"], "PASS")

    def test_version_mismatch_leaves_playmode_unrun(self):
        saved = self.simulate(version="6000.3.19f1")
        self.assertEqual(saved["status"], "FAIL")
        self.assertEqual(saved["checks"]["PlayMode + performance"]["status"], "NOT RUN")
