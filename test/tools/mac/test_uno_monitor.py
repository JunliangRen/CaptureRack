import unittest

from uno_monitor import Desktop


def word(text, left, y):
    return {"text": text, "left": left, "width": 60, "y": y}


class MonitorLocatorTests(unittest.TestCase):
    def setUp(self):
        self.ui = Desktop.__new__(Desktop)

    def test_full_spectrum_uses_layout_row_even_with_an_exact_instrument_match(self):
        self.ui.words = [word("Spectrum", 800, 492), word("Focus", 24, 124),
                         word("5 Spectrum", 300, 125)]
        position = self.ui.layout_option("Spectrum")
        self.assertTrue(300 < position[0] < 360)
        self.assertEqual(125, position[1])

    def test_missing_layout_never_falls_back_to_the_instrument(self):
        self.ui.words = [word("Focus", 24, 124), word("Spectrum", 800, 492)]
        self.assertIsNone(self.ui.layout_option("Spectrum"))
        self.ui.words.pop(0)
        self.assertIsNone(self.ui.layout_option("Spectrum"))

    def test_exact_preview_skips_the_transport_and_strips_ocr_icon(self):
        self.ui.words = [word("Stop preview", 20, 680), word("Preview settings", 90, 200),
                         word("_ Preview", 570, 162)]
        self.assertEqual((600, 162), self.ui.locate("Preview", exact=True))
        self.ui.words.pop()
        self.assertIsNone(self.ui.locate("Preview", exact=True))

    def test_internal_underscore_is_part_of_the_label(self):
        self.ui.words = [word("Preview_options", 80, 200)]
        self.assertIsNone(self.ui.locate("Preview", exact=True))
        self.assertEqual((110, 200), self.ui.locate("Preview_options", exact=True))
