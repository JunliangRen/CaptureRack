"""Require every portable runner to execute and pass the same cases in each suite."""

import argparse
from collections import Counter
from pathlib import Path
import xml.etree.ElementTree as ET


def passed_cases(path):
    root = ET.parse(path).getroot()
    results = root.findall("./{*}Results/{*}UnitTestResult")
    failures = [case.get("testName") for case in results if case.get("outcome") != "Passed"]
    if failures:
        raise ValueError(f"{path}: failed or skipped cases: {failures}")
    counters = root.find("./{*}ResultSummary/{*}Counters")
    if not results or counters is None or any(
        int(counters.attrib[key]) != len(results) for key in ("total", "executed", "passed")
    ):
        raise ValueError(f"{path}: empty or incomplete test results")
    names = Counter(case.get("testName", "") for case in results)
    if any(not name or name.startswith("<unknown test ID ") for name in names):
        raise ValueError(f"{path}: runner did not identify every executed test")
    return names


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reference", type=Path, help="reference runner artifact directory")
    parser.add_argument("other", nargs="+", type=Path, help="other runner artifact directories")
    args = parser.parse_args()
    for suite in ("monitoring.trx", "qc.trx"):
        reference = passed_cases(args.reference / suite)
        for directory in args.other:
            cases = passed_cases(directory / suite)
            if cases != reference:
                raise ValueError(f"{directory / suite}: missing {reference - cases}, extra {cases - reference}")
        print(f"{suite}: all {reference.total()} cases passed on all {1 + len(args.other)} runners")


if __name__ == "__main__":
    main()
