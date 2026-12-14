"""Unity の CI 判定に対する、Unity ライセンス不要の回帰試験。"""

import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from xml.etree import ElementTree as ET

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))
import check_unity_results as unity  # noqa: E402


class UnityResultsTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.folder = Path(directory.name)
        self.root = ET.Element("test-run", result="Passed", total="1", passed="1",
                               failed="0", skipped="0", inconclusive="0")
        self.suite = ET.SubElement(self.root, "test-suite", type="Assembly", name="VLat.Tests.Play.dll")
        properties = ET.SubElement(self.suite, "properties")
        self.platform = ET.SubElement(properties, "property", name="platform", value="PlayMode")
        self.case = ET.SubElement(self.suite, "test-case", result="Passed", fullname=unity.PERFORMANCE)
        self.output = ET.SubElement(self.case, "output")
        self.measure(300, 0)

    def measure(self, cpu, gc):
        self.output.text = "##performancetestresult2:" + json.dumps({
            "Name": unity.PERFORMANCE,
            "SampleGroups": [
                {"Name": "VLat.EvaluateNow.MedianPerFrame", "Samples": [cpu]},
                {"Name": "VLat.EvaluateNow.SteadyState.GCAllocCalls", "Samples": [gc]},
            ],
        })

    def check(self, mode="PlayMode"):
        ET.ElementTree(self.root).write(self.folder / (mode.lower() + "-results.xml"))
        return unity.check(self.folder, mode)

    def test_valid_modes_and_budget_boundary(self):
        self.assertIn("300.00 us/frame", self.check())
        self.suite.set("name", "VLat.Tests.Edit.dll")
        self.platform.set("value", "EditMode")
        self.case.set("fullname", "VLat.Tests.Edit.Example")
        self.assertIn("1/1", self.check("EditMode"))

    def test_missing_or_wrong_report(self):
        with self.assertRaises(ValueError):
            unity.check(self.folder, "EditMode")
        with self.assertRaises(ValueError):
            self.check("EditMode")
        self.suite.set("name", "Other.dll")
        with self.assertRaises(ValueError):
            self.check()

    def test_incomplete_execution(self):
        for key, value in (("failed", "1"), ("inconclusive", "1"), ("skipped", "1"), ("total", "2")):
            previous = self.root.get(key)
            self.root.set(key, value)
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.check()
            self.root.set(key, previous)
        self.case.set("result", "Skipped")
        with self.assertRaises(ValueError):
            self.check()
        self.suite.remove(self.case)
        self.root.attrib.update(total="0", passed="0")
        with self.assertRaises(ValueError):
            self.check()

    def test_missing_performance_test_or_measurements(self):
        self.output.text = ""
        with self.assertRaises(ValueError):
            self.check()
        self.measure(12, 0)
        self.case.set("fullname", "VLat.Tests.Play.Other")
        with self.assertRaises(ValueError):
            self.check()

    def test_budget_failure_or_invalid_measurement(self):
        for cpu, gc in ((300.01, 0), (15, 1), (float("nan"), 0), (None, 0), (1, -1)):
            self.measure(cpu, gc)
            with self.subTest(cpu=cpu, gc=gc), self.assertRaises(ValueError):
                self.check()


class CoverageGateTests(unittest.TestCase):
    def test_requires_identifiable_core_lines_and_one_current_report(self):
        with tempfile.TemporaryDirectory() as directory:
            report = Path(directory) / "Cobertura.xml"

            def verify(expected):
                result = subprocess.run([sys.executable, str(SCRIPTS / "check_coverage.py"), directory,
                                         "--minimum", "0.80", "--require-package"], capture_output=True)
                self.assertEqual(result.returncode, expected, result.stderr)

            verify(1)
            report.write_text('<coverage line-rate="1"/>')
            verify(1)
            root = ET.Element("coverage", {"line-rate": "1"})
            package = ET.SubElement(root, "package", name="VLat.Core.Tests")
            for hits in (1, 1, 1, 1, 0):
                ET.SubElement(package, "line", hits=str(hits))
            ET.ElementTree(root).write(report)
            verify(1)
            package.set("name", "VLat.Core")
            ET.ElementTree(root).write(report)
            verify(0)
            ET.SubElement(package, "line", hits="0")
            ET.ElementTree(root).write(report)
            verify(1)
            ET.ElementTree(root).write(Path(directory) / "older.xml")
            verify(1)
