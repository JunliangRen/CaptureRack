import json
from pathlib import Path
import tempfile
import unittest

from verify import verify_named_card


class NamedDeckLinkWindowTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name).resolve()
        self.paths = [self.folder / f"clip{i}.mov" for i in (1, 2)]
        self.card = dict(Name="Card", VideoInput="HDMI", AudioInput="Embedded", outcome="recorded",
                         paths=list(map(str, self.paths)))
        self.reports = []
        for path in self.paths:
            path.write_bytes(b"mov")
            counts = dict(videoFrames=12, audioSampleFrames=23040)
            capture = dict(device="Card", videoSource="HDMI", audioSource="Embedded", expected=counts.copy(),
                           captureError=None, missingVideoFrames=0, inputModeChanged=False, validVideoFrames=12,
                           noInputFrames=0)
            self.reports.append(dict(file=str(path), fileBytes=3, capture=capture,
                                     qc=dict(status="Passed", problems=[], decoded=counts.copy())))

    def verify(self):
        (self.folder / "card.json").write_text(json.dumps(self.card))
        for path, report in zip(self.paths, self.reports):
            path.with_suffix(".capture.json").write_text(json.dumps(report))
        return verify_named_card(self.folder, "Card")

    def test_reports_distinguish_valid_mixed_and_missing_input_with_intact_recordings(self):
        self.assertEqual("valid-input", self.verify())
        for index, expected in enumerate(("mixed-signal", "no-input")):
            self.reports[index]["capture"].update(validVideoFrames=0, noInputFrames=12)
            self.assertEqual(expected, self.verify())

    def test_video_only_input_and_an_audio_count_mismatch(self):
        report = self.reports[0]
        report["capture"]["expected"]["audioSampleFrames"] = report["qc"]["decoded"]["audioSampleFrames"] = 0
        self.assertEqual("valid-input", self.verify())
        report["capture"]["expected"]["audioSampleFrames"] = 1
        with self.assertRaises(AssertionError):
            self.verify()

    def test_report_uses_the_labels_of_the_verified_connector_ids(self):
        self.card.update(selectedVideo="Composante", selectedAudio="Intégré")
        for report in self.reports:
            report["capture"].update(videoSource=self.card["selectedVideo"], audioSource=self.card["selectedAudio"])
        self.assertEqual("valid-input", self.verify())

    def test_diagnostic_without_recording(self):
        self.card["paths"] = []
        for outcome in ("no-input", "no-detected-mode"):
            self.card["outcome"] = outcome
            self.assertEqual(outcome, self.verify())

    def test_reject_lost_data_wrong_source_or_failed_qc_in_either_segment(self):
        for index in range(2):
            for section, key, value in (("capture", "device", "Other"), ("capture", "videoSource", "SDI"),
                                        ("capture", "validVideoFrames", 11), ("capture", "inputModeChanged", True),
                                        ("capture", "missingVideoFrames", 1), ("capture", "captureError", "write"),
                                        ("qc", "status", "Failed"), ("qc", "problems", ["truncated"]),
                                        ("qc", "decoded", dict(videoFrames=12, audioSampleFrames=23039))):
                with self.subTest(index=index, key=key):
                    target = self.reports[index][section]
                    old = target[key]
                    target[key] = value
                    with self.assertRaises(AssertionError):
                        self.verify()
                    target[key] = old

    def test_duplicate_segment_and_missing_file(self):
        self.card["paths"][1] = self.card["paths"][0]
        with self.assertRaises(AssertionError):
            self.verify()
        self.card["paths"] = list(map(str, self.paths))
        self.paths[0].unlink()
        with self.assertRaises(AssertionError):
            self.verify()
