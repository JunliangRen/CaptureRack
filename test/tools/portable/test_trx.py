import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "tools"))
from verify_portable_tests import passed_cases


class PortableReportTests(unittest.TestCase):
    def read(self, *rows, total=None):
        root = ET.Element("TestRun")
        results = ET.SubElement(root, "Results")
        for name, outcome in rows:
            ET.SubElement(results, "UnitTestResult", testName=name, outcome=outcome)
        count = str(len(rows) if total is None else total)
        ET.SubElement(ET.SubElement(root, "ResultSummary"), "Counters", total=count, executed=count, passed=count)
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "qc.trx"
            ET.ElementTree(root).write(path)
            return passed_cases(path)

    def test_compares_each_named_theory_row_and_its_multiplicity(self):
        self.assertEqual(self.read(("Theory(1)", "Passed"), ("Theory(1)", "Passed"), ("Theory(2)", "Passed")),
                         {"Theory(1)": 2, "Theory(2)": 1})

    def test_rejects_unknown_and_absent_names_even_when_every_result_passed(self):
        for name in ("", "<unknown test ID a6ff1eee>"):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "identify"):
                self.read((name, "Passed"))

    def test_rejects_skipped_failed_and_missing_results(self):
        for outcome in ("Failed", "NotExecuted"):
            with self.subTest(outcome=outcome), self.assertRaises(ValueError):
                self.read(("case", outcome))
        with self.assertRaises(ValueError):
            self.read(("case", "Passed"), total=2)
