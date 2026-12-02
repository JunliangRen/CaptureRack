import math
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from PIL import Image

from compare_capture import LIMITS, compare_bounds, snapshot


class CaptureLayoutTests(unittest.TestCase):
    def setUp(self):
        self.reference = {name: [100, 40, 26, 26] for name in LIMITS}

    def test_font_rounding_preserves_layout(self):
        candidate = dict(self.reference, QuickSourceButton=[112, 41, 31, 26])
        compare_bounds(self.reference, candidate)

    def test_displaced_dock_and_missing_or_invalid_controls_fail(self):
        for candidate in (dict(self.reference, InspectorPanel=[103, 40, 26, 26]),
                          dict(self.reference, InputHeading=[math.nan, 40, 26, 26]),
                          dict(self.reference, PinInspectorButton=[])):
            with self.subTest(candidate=candidate), self.assertRaises(ValueError):
                compare_bounds(self.reference, candidate)
        with self.assertRaises(KeyError):
            compare_bounds(self.reference, {})

    def test_overlay_allows_a_footer_row_but_requires_a_fixed_dock_edge(self):
        reference = dict(self.reference)
        del reference["PinInspectorButton"]
        compare_bounds(reference, dict(reference, InspectorPanel=[100, 40, 26, 48]), overlay=True)
        for current in (dict(reference, InspectorPanel=[104, 40, 26, 48]), self.reference):
            with self.subTest(current=current), self.assertRaises(ValueError):
                compare_bounds(reference, current, overlay=True)

    def test_fractional_dpi_rounds_one_physical_pixel(self):
        with TemporaryDirectory() as folder:
            image = Image.effect_noise((1921, 1200), 40).convert("RGB")
            image.save(Path(folder) / "preview.bmp")
            self.assertEqual((1280, 800), snapshot(Path(folder), "preview").size)
            image.resize((1923, 1200)).save(Path(folder) / "preview.bmp")
            with self.assertRaises(ValueError):
                snapshot(Path(folder), "preview")

    def test_blank_and_wrong_size_captures_fail(self):
        with TemporaryDirectory() as folder:
            for size in ((1280, 800), (1024, 768)):
                Image.new("RGB", size).save(Path(folder) / "rf-file.bmp")
                with self.subTest(size=size), self.assertRaises(ValueError):
                    snapshot(Path(folder), "rf-file")
