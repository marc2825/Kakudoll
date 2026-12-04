"""保存済み結果の再判定スクリプトが、NaN の行を FAIL にすることの試験。

Python の max() は並び順によって NaN を落とす（max([1.0, nan]) は 1.0）。NaN が先頭でも末尾でも FAIL になることを確かめる。
"""
from __future__ import annotations

import csv
import shutil
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))

import check_appearance_gpu_results as appearance  # noqa: E402
import check_view_editing_v04_results as v04  # noqa: E402


def _results(pattern: str) -> Path:
    found = sorted((ROOT / "experiments").glob(pattern))
    if not found:
        raise unittest.SkipTest("保存済みの結果がありません: " + pattern)
    return found[-1]


def _inject_nan(path: Path, column: str, row_index: int) -> None:
    with path.open(newline="", encoding="utf-8") as f:
        reader = csv.DictReader(f)
        fields = reader.fieldnames
        rows = list(reader)
    rows[row_index][column] = "NaN"
    with path.open("w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, fieldnames=fields)
        writer.writeheader()
        writer.writerows(rows)


class ResultCheckNanTests(unittest.TestCase):
    def _copy(self, source: Path) -> Path:
        temp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, temp)
        target = temp / source.name
        shutil.copytree(source, target)
        return target

    def test_appearance_geometry_nan_fails_wherever_it_is(self):
        source = _results("AppearanceGpu/results/*-r2")
        for index in (0, -1):
            with self.subTest(index=index):
                root = self._copy(source)
                _inject_nan(root / "geometry.csv", "max_error_mm", index)
                line = next(l for l in appearance.verdicts(root) if l.startswith("G1 "))
                self.assertIn(" FAIL ", line, line)

    def test_appearance_lut_nan_fails_wherever_it_is(self):
        source = _results("AppearanceGpu/results/*-r2")
        for index in (0, -1):
            with self.subTest(index=index):
                root = self._copy(source)
                path = root / "appearance-lut.csv"
                with path.open(newline="", encoding="utf-8") as f:
                    rows = list(csv.DictReader(f))
                values = [i for i, r in enumerate(rows) if r["samples"] == "256" and r["kind"] == "value"]
                _inject_nan(path, "max_abs_error", values[index])
                line = next(l for l in appearance.verdicts(root) if l.startswith("A1 "))
                self.assertIn(" FAIL ", line, line)

    def test_v04_lut_nan_fails_wherever_it_is(self):
        source = _results("ViewEditingV04/results/*")
        for index in (0, -1):
            with self.subTest(index=index):
                root = self._copy(source)
                path = root / "v04-lut.csv"
                with path.open(newline="", encoding="utf-8") as f:
                    rows = list(csv.DictReader(f))
                values = [i for i, r in enumerate(rows) if r["kind"] == "value"]
                _inject_nan(path, "max_abs_error", values[index])
                line = next(l for l in v04.verdicts(root) if l.startswith("A1-P "))
                self.assertIn(" FAIL ", line, line)

    def test_finite_rows_keep_their_verdicts(self):
        self.assertEqual(appearance.worst(["1.0", "3.0", "2.0"]), 3.0)
        self.assertEqual(v04.nan_max(["1.0", "3.0", "2.0"]), 3.0)
        self.assertNotEqual(appearance.worst(["1.0", "nan"]), appearance.worst(["1.0", "nan"]))


if __name__ == "__main__":
    unittest.main()
