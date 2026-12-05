import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from verify_qc_close import verify_cancelled_report


class CloseDuringQcTests(unittest.TestCase):
    def test_requires_complete_cancellation_for_the_selected_file(self):
        with tempfile.TemporaryDirectory() as temp:
            source = Path(temp) / "clip.mov"
            source.write_bytes(b"source")
            report = source.with_suffix(".capture.json")
            with self.assertRaises(FileNotFoundError):
                verify_cancelled_report(source)
            report.write_text("{")
            with self.assertRaises(json.JSONDecodeError):
                verify_cancelled_report(source)

            valid = {"file": str(source), "fileBytes": 6, "qc": {"status": "Cancelled", "decoded": None}}
            report.write_text(json.dumps(valid))
            verify_cancelled_report(source)
            for change in ({"file": "other.mov"}, {"fileBytes": 0},
                           {"qc": {"status": "Passed", "decoded": None}},
                           {"qc": {"status": "Cancelled", "decoded": {"videoFrames": 1}}}):
                with self.subTest(change=change):
                    report.write_text(json.dumps(valid | change))
                    with self.assertRaises(AssertionError):
                        verify_cancelled_report(source)
