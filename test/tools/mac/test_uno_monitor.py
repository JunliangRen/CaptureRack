import unittest
from unittest.mock import Mock, call, patch

from PIL import Image

from uno_monitor import Desktop, WindowWaitTimeout, qc_fixture_row


def word(text, left, y):
    return {"text": text, "left": left, "width": 60, "y": y}


class MonitorLocatorTests(unittest.TestCase):
    def setUp(self):
        self.ui = Desktop.__new__(Desktop)

    def test_capture_drawer_distinguishes_its_title_from_the_toggle_tooltip(self):
        self.ui.helper = "helper"
        self.ui.process = Mock(pid=42)
        for show, x in [(False, 0), (True, 100)]:
            # Vision can return both labels while the pointer stays on the toggle.
            tooltip = word("Capture", x + 940, 115)
            heading = word("| Capture", x + 730, 131)
            closed, opened = [tooltip], [heading, tooltip]
            before, after = (closed, opened) if show else (opened, closed)
            frames = iter([before, before, after])

            def wait(name, label):
                self.ui.words = [word("QC Center", x + 243, 78), *next(frames)]

            self.ui.wait = wait
            with (
                self.subTest(show=show),
                patch("uno_monitor.command", return_value='{"X":%d,"Width":1024}' % x),
                patch.object(self.ui, "header_icon") as toggle,
            ):
                self.ui.inspector(show)
                toggle.assert_called_once_with("toggle-inspector", 60)
                self.assertIsNone(next(frames, None))

    def test_finder_qc_row_ignores_column_rule_but_requires_the_expected_file(self):
        others = [word(text, 20, 30) for text in ("Baseline.mov", "Baseline x.ts", "Baseline a.mov.bak",
                                                 "BaselineX a.mov", "Other Baseline a.mov", "Open|")]
        self.assertIsNone(qc_fixture_row(others, "Baseline", "clean.mov"))
        for text in ("Baseline ieep3yhs.mov|", "Baseline_xyz.mov", "Baseline abc.MOV |", "Baseline test.mov"):
            row = word(text, 20, 40)
            self.assertIs(row, qc_fixture_row(others + [row], "Baseline", "clean.mov"))

    def test_rf_clock_skips_format_labels_and_uses_the_timeline(self):
        self.ui.words = [word("Sample rate 20 MSPS", 80, 200), word("Live frame - 624 x 576", 40, 115)]
        self.assertIsNone(self.ui.rf_clock())
        self.ui.words.append(word("00:00:16.8 / 00:00:48.0", 850, 665))
        self.assertEqual(665, self.ui.rf_clock()["y"])
        self.assertIsNone(self.ui.rf_sample(960_000_000))

    def test_rf_cursor_preserves_one_field_within_a_clock_tick(self):
        for current in (0, 335_600_000, 336_000_000, 960_000_000):
            for sep in (",", " ", ".", ""):
                self.ui.words = [word(f"{current:,}".replace(",", sep), 750, 660), word("/", 825, 660),
                                 word("960,000,000 samples", 840, 660)]
                self.assertEqual(current, self.ui.rf_sample(960_000_000))

    def test_rf_cursor_waits_for_requested_field_before_hovering_rearranged_clock(self):
        clock = "00:00:16.5 / 00:00:48.0"
        self.ui.helper = "helper"
        for previous, target in (("Field 2", "Field 1"), ("Field 1", "Field 2")):
            with self.subTest(target=target), patch("uno_monitor.command") as command:
                def wait(name, label, *, ready, **kwargs):
                    if label == "Play":
                        self.ui.words = [word(clock, 880, 615), word(previous, 780, 595)]
                        self.assertFalse(ready())
                        self.ui.words = [word(clock, 880, 615), word("Field order unspecified", 350, 205)]
                        self.assertFalse(ready())
                        command.assert_not_called()
                        self.ui.words = [word(clock, 890, 611), word(target, 780, 595)]
                    else:
                        self.ui.words = [word("331,598,746 / 960,000,000 samples", 800, 570)]
                    self.assertTrue(ready())

                self.ui.wait = wait
                self.assertEqual(331_598_746, self.ui.read_rf_cursor("step", 960_000_000, field=target))
                self.assertEqual([call("helper", "hover", 920, 611), call("helper", "hover", 920, 521)],
                                 command.call_args_list)

    def test_seek_leaves_slider_before_reading_the_clock(self):
        self.ui.helper = "helper"
        self.ui.words = [word("00:00:16.5 / 00:00:48.0", 880, 615)]
        image = Image.new("RGB", (1024, 768))
        image.paste("white", (210, 624, 851, 625))
        self.ui.wait = lambda *args: None
        self.ui.shot = lambda name: image
        with patch("uno_monitor.command") as command:
            self.ui.click_seek(.35)
            self.assertEqual([call("helper", "click", 434, 624), call("helper", "hover", 434, 534)],
                             command.call_args_list)

    def test_rf_cursor_reenters_the_clock_after_a_missed_hover(self):
        self.ui.helper = "helper"
        clock = "00:00:16.5 / 00:00:48.0"
        attempts = 0

        def wait(name, label, *, ready, **kwargs):
            nonlocal attempts
            if label == "Play":
                self.ui.words = [word(clock, 880, 615 - attempts * 4), word("Field 2", 750, 595)]
                self.assertTrue(ready())
            else:
                attempts += 1
                if attempts == 1:
                    raise WindowWaitTimeout("missing samples")
                self.ui.words = [word("331,598,746 / 960,000,000 samples", 800, 570)]
                self.assertTrue(ready())

        self.ui.wait = wait
        with patch("uno_monitor.command") as command:
            self.assertEqual(331_598_746, self.ui.read_rf_cursor("seek", 960_000_000, field="Field 2"))
            self.assertEqual([call("helper", "hover", 910, y) for y in (615, 525, 611, 521)],
                             command.call_args_list)

    def test_rf_cursor_fails_if_the_sample_tooltip_never_opens(self):
        self.ui.helper = "helper"
        self.ui.words = [word("00:00:16.5 / 00:00:48.0", 880, 615)]
        attempts = 0

        def wait(name, label, **kwargs):
            nonlocal attempts
            if label == "samples":
                attempts += 1
                raise WindowWaitTimeout("missing samples")

        self.ui.wait = wait
        with patch("uno_monitor.command") as command:
            with self.assertRaisesRegex(AssertionError, "missing samples"):
                self.ui.read_rf_cursor("seek", 960_000_000)
            self.assertEqual(2, attempts)
            self.assertEqual(call("helper", "hover", 910, 525), command.call_args)

    def test_rf_cursor_rejects_other_files_and_out_of_range_readings(self):
        for text in ("400,000 / 800,000 samples", "960,000,001 / 960,000,000 samples",
                     "400,000 samples", "400,000 / ... samples"):
            self.ui.words = [word(text, 850, 665)]
            self.assertIsNone(self.ui.rf_sample(960_000_000))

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
