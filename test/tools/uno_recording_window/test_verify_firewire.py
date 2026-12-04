import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from verify_firewire import check_clips


class PhysicalTapeWindowTests(unittest.TestCase):
    device = "ieee1394:0123456789abcdef"

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name).resolve()

    def save(self, name, obj):
        Path(name).write_text(json.dumps(obj), encoding="utf8")

    def clips(self, stride):
        paths = []
        for index in range(2):
            path = self.folder / (str(index) + (".dv" if not stride else ".ts"))
            data = bytes(120000) if not stride else (b"\x01" * (stride - 188) + b"\x47" + bytes(187)) * 5
            path.write_bytes(data)
            report = {"input_path": str(path), "success": True, "analysis": {"input_bytes": len(data), "trailing_bytes": 0}}
            if stride:
                report.update(format=f"ts{stride}")
                report["analysis"]["packets"] = 5
            else:
                report["analysis"].update(frames=1, format_changes=0, first_frame={"frame_bytes": 120000})
            self.save(str(path) + ".window-qc.json", report)
            self.save(str(path) + ".inspector.json", {"id": self.device, "device": "deck " + self.device, "displayed": 35,
                                                     "format": "DV" if not stride else "TS", "statistics": "5"})
            paths.append(str(path))
        self.save(self.folder / "firewire-window.json", paths)
        return paths

    def verify(self, codec="dvvideo", frames=1):
        probe = {"streams": [{"codec_name": codec, "nb_read_frames": str(frames)}]}
        with patch("verify_firewire.subprocess.check_output", return_value=json.dumps(probe).encode()):
            return check_clips(self.folder, uno=True, device=self.device)

    def test_negotiated_ntsc_dv_and_both_ts_strides(self):
        for stride in (0, 188, 192):
            with self.subTest(stride=stride):
                self.clips(stride)
                suffix = ".ts" if stride else ".dv"
                self.assertEqual([suffix, suffix], self.verify("h264" if stride else "dvvideo"))

    def test_report_must_belong_to_each_clip(self):
        first, second = self.clips(188)
        Path(second + ".window-qc.json").write_bytes(Path(first + ".window-qc.json").read_bytes())
        with self.assertRaises(AssertionError):
            self.verify()

    def test_wrong_selected_device_is_rejected(self):
        first, _ = self.clips(0)
        self.save(first + ".inspector.json", {"id": "simulate:dv-pal"})
        with self.assertRaises(AssertionError):
            self.verify()

    def test_prefix_cannot_mask_corrupted_sync(self):
        first, _ = self.clips(192)
        with open(first, "r+b") as stream:
            stream.seek(192 * 4 + 4)
            stream.write(b"\x00")
        with self.assertRaises(AssertionError):
            self.verify()

    def test_dv_decode_count_matches_qc(self):
        self.clips(0)
        with self.assertRaises(AssertionError):
            self.verify(frames=2)
