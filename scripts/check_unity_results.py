#!/usr/bin/env python3
"""Unity Test Framework の NUnit XML から実行結果と PlayMode の性能試験を確認する。"""

import argparse
import json
import math
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

ASSEMBLIES = {"EditMode": "VLat.Tests.Edit.dll", "PlayMode": "VLat.Tests.Play.dll"}
PERFORMANCE = "VLat.Tests.Play.VlatRuntimePerformanceTests.EvaluateNow_ReferenceWorkload_MeetsCpuAndGcBudgets"


def performance_summary(case: ET.Element) -> str:
    # com.unity.test-framework.performance 3.0.3 が各試験の output に書く計測値。
    marker = "##performancetestresult2:"
    records = [json.loads(line[len(marker):]) for line in case.findtext("output", "").splitlines()
               if line.startswith(marker)]
    if len(records) != 1 or records[0]["Name"] != PERFORMANCE:
        raise ValueError("missing or ambiguous performance measurements")

    def metric(name: str) -> float:
        groups = [g for g in records[0]["SampleGroups"] if g["Name"] == name]
        if len(groups) != 1 or len(groups[0]["Samples"]) != 1:
            raise ValueError(f"expected one measurement for {name}")
        value = groups[0]["Samples"][0]
        if type(value) not in (int, float) or not math.isfinite(value) or value < 0:
            raise ValueError(f"invalid measurement for {name}")
        return value

    cpu = metric("VLat.EvaluateNow.MedianPerFrame")
    gc = metric("VLat.EvaluateNow.SteadyState.GCAllocCalls")
    if cpu > 300 or gc != 0:
        raise ValueError(f"performance budget exceeded ({cpu} us/frame, {gc} GC.Alloc calls)")
    return f"median {cpu:.2f} us/frame, GC.Alloc {gc:g} calls"


def check(path: Path, mode: str) -> str:
    if path.is_dir():
        # GameCI の Linux runner は <platform>-results.xml に出力する。
        matches = [p for p in path.glob("*-results.xml") if p.name.lower() == mode.lower() + "-results.xml"]
        if len(matches) != 1:
            raise ValueError(f"expected one {mode} results XML")
        path = matches[0]
    root = ET.parse(path).getroot()
    platform = root.find("./test-suite/properties/property[@name='platform']")
    if root.tag != "test-run" or platform is None or platform.get("value") != mode:
        raise ValueError(f"expected Unity {mode} test results")
    cases = root.findall(".//test-case")
    if (not cases or root.get("result") != "Passed"
            or any(root.get(k) != str(len(cases)) for k in ("total", "passed"))
            or any(root.get(k) != "0" for k in ("failed", "skipped", "inconclusive"))
            or any(c.get("result") != "Passed" for c in cases)):
        raise ValueError(f"{mode} tests missing, incomplete or not all passed")
    assembly = ASSEMBLIES[mode]
    own = root.findall(f".//test-suite[@type='Assembly'][@name='{assembly}']//test-case")
    if not own:
        raise ValueError(f"no tests executed for {assembly}")
    summary = f"{mode} passed {len(cases)}/{len(cases)} ({len(own)} in {assembly})"
    if mode == "PlayMode":
        perf = [c for c in own if c.get("fullname") == PERFORMANCE]
        if len(perf) != 1:
            raise ValueError("expected the VLat CPU/GC performance test exactly once")
        summary += ", " + performance_summary(perf[0])
    return summary


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=ASSEMBLIES)
    parser.add_argument("results", type=Path)
    args = parser.parse_args()
    try:
        print(check(args.results, args.mode))
    except (OSError, ET.ParseError, ValueError, TypeError, KeyError, OverflowError) as exc:
        print(f"FAIL: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
