"""Exercise the archived Apple Silicon app using its real window, pictures and PCM meters."""

from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack
import json
import os
from pathlib import Path
import plistlib
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import time

from PIL import Image, ImageChops

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from create_uno_qc_fixtures import create_fixtures
from uno_monitor_pixels import chart_span, chroma_points, rail_lengths, parade_traces, pcm_tone_peaks, trace_pixels
from speaker.verify_loopback import check_output, read_pcm, test_outputs
from uno_rf_playback import create_carriers, create_iq_steps, iq_canvas, require_carrier, require_iq_window
from uno_recording_window.verify import check_clip
from uno_recording_window.hifi_fixture import stereo_fixture
from verify_iq_flac import verify_iq_flac


def command(*args):
    return subprocess.check_output([str(arg) for arg in args], text=True, timeout=30).strip()


def ffmpeg_children(process, *, whole_group=False):
    scope = "-g" if whole_group else "-P"
    result = subprocess.run(["pgrep", scope, str(process.pid), "-i", "ffmpeg"], text=True, capture_output=True)
    assert result.returncode in (0, 1), result.stderr
    return result.stdout.split()


class WindowWaitTimeout(AssertionError):
    pass


class Desktop:
    def __init__(self, folder, process):
        self.folder = folder
        self.process = process
        self.helper = folder / "controls"
        self.screen = tuple(float(value) for value in command(self.helper, "screen").split())
        self.words = []

    def shot(self, name):
        if self.process.poll() is not None:
            raise RuntimeError(f"Application exited unexpectedly ({self.process.returncode})")
        path = self.folder / f"{name}.png"
        command("screencapture", "-x", "-D", "1", path)
        with Image.open(path) as original:
            # Use screen points both for OCR/clicks and measurements, including Retina hosts.
            return original.convert("RGB").resize(tuple(round(v) for v in self.screen))

    def locate(self, label, *, exact=False, words=None):
        words = self.words if words is None else words
        label = label.casefold()
        for item in words:
            text = re.sub(r"^[\W_]+|\s+[v∨⌄]$|[\s|∨⌄]+$", "", item["text"].strip(), flags=re.I).casefold()
            if text == label:
                return round(item["left"] + item["width"] / 2), round(item["y"])
        if exact:
            return None
        # Vision sometimes merges the initial I of the input badge with its status dot.
        pattern = {"p-p": r"\bp[.· -]+p\b", "input present": r"\b(?:i?n)?put present\b", "open rf file": r"\bopen rf? file\b"}.get(
            label, r"\b" + re.escape(label) + r"\b")
        for item in words:
            text = item["text"].strip().casefold()
            match = re.search(pattern, text)
            if match:
                offset = (match.start() + len(label) / 2) / len(text)
                return round(item["left"] + item["width"] * offset), round(item["y"])
        return None

    def wait(self, name, label, seconds=30, *, exact=False, ready=None):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            shot = self.shot(name)
            self.words = json.loads(command(self.helper, "ocr", self.folder / f"{name}.png"))
            (self.folder / f"{name}.json").write_text(json.dumps(self.words))
            location = self.locate(label, exact=exact)
            if location and (ready is None or ready()):
                return shot
            if any("network" in item["text"].lower() for item in self.words):
                deny = self.locate("Don’t Allow") or self.locate("Don't Allow")
                if deny:
                    command(self.helper, "click", *deny)
            time.sleep(.12)
        raise WindowWaitTimeout(f"{label} absent on {name}: {self.words}")

    def click(self, name, label, *, exact=False):
        self.wait(name, label, exact=exact)
        command(self.helper, "click", *self.locate(label, exact=exact))

    def layout_option(self, label):
        anchor = self.locate("Focus")
        if anchor:
            row = [word for word in self.words if abs(word["y"] - anchor[1]) < 12]
            return self.locate(label, words=row)
        return None

    def click_layout(self, name, label):
        self.wait(name, "Focus", ready=lambda: self.layout_option(label))
        command(self.helper, "click", *self.layout_option(label))

    def source_in_header(self, label):
        anchor = self.locate("QC Center")
        if anchor:
            row = [word for word in self.words if abs(word["y"] - anchor[1]) < 12 and word["left"] > anchor[0]]
            return self.locate(label, words=row)
        return None

    def open_sources(self, name, current):
        self.wait(name, "QC Center", ready=lambda: self.source_in_header(current))
        command(self.helper, "click", *self.source_in_header(current))

    def header_icon(self, name, offset):
        self.wait(name, "QC Center")
        win = json.loads(command(self.helper, "window", self.process.pid))
        command(self.helper, "click", round(win["X"] + win["Width"] - offset), self.locate("QC Center")[1])

    def inspector(self, show):
        win = json.loads(command(self.helper, "window", self.process.pid))
        def visible():
            self.wait("capture-toolbar", "QC Center")
            nav_y = self.locate("QC Center")[1]
            # The drawer has its own Capture heading, even when its settings
            # have been scrolled. Exclude the trailing header buttons and their
            # "Capture" tooltip, which can remain visible after the drawer closes.
            return any("capture" in word["text"].casefold() and
                       win["X"] + win["Width"] * .65 < word["left"] < win["X"] + win["Width"] - 140 and
                       nav_y + 32 <= word["y"] <= nav_y + 68 for word in self.words)
        if visible() == show:
            return
        self.header_icon("toggle-inspector", 60)
        deadline = time.monotonic() + 8
        while visible() != show:
            if time.monotonic() >= deadline:
                raise AssertionError(f"Capture drawer did not change to visible={show}")

    def inspector_field(self, label, name, *, room=32):
        self.inspector(True)
        win = json.loads(command(self.helper, "window", self.process.pid))
        for delta in (0, 1250, -220, -220, -220, -220, -220, -220, -220):
            if delta:
                command(self.helper, "scroll", round(win["X"] + win["Width"] - 110),
                        round(win["Y"] + win["Height"] * .6), delta)
            self.wait(name, "QC Center")
            point = self.locate(label, exact=True)
            if point and point[0] > win["X"] + win["Width"] * .65 and point[1] + room < win["Y"] + win["Height"] - 80:
                return point
        raise AssertionError(f"{label} absent in the capture drawer")

    def audio_button(self, name, menu=False):
        # Locate the shared Preview label on the toolbar, then its adjacent split button.
        # Ignore footer commands and allow the override dot and chevron that
        # Vision sometimes includes on either side of the toolbar caption.
        def toolbar_label():
            header = self.locate("QC Center")
            if not header:
                return None
            return next(((word, match.end()) for word in self.words
                         if header[1] + 15 < word["y"] < header[1] + 110 and
                         (match := re.search(r"\bpreview\b", word["text"], re.I))), None)

        self.wait(name, "Preview", ready=toolbar_label)
        label, end = toolbar_label()
        x = label["left"] + label["width"] * end / len(label["text"]) + 53
        if menu:
            # The channel badge is visible for multichannel sources.
            x += 25 + (30 if self.locate("7-8") or self.locate("1-2") else 0)
        command(self.helper, "click", round(x), round(label["y"]))

    def listening(self, enabled, name):
        settings = self.folder / "home/preferences.json"
        def selected():
            return json.loads(settings.read_text(encoding="utf-8-sig")).get("AudioMonitorEnabled", False)
        if selected() != enabled:
            self.audio_button(name)
        deadline = time.monotonic() + 5
        while selected() != enabled:
            if time.monotonic() >= deadline:
                raise AssertionError(f"Speaker toggle did not select {enabled}")
            time.sleep(.1)

    def open_rf(self):
        self.inspector_field("Device", "rf-device", room=110)
        win = json.loads(command(self.helper, "window", self.process.pid))
        self.wait("rf-open", "Open RF file")
        # The empty picture also displays the filename prompt. Click the
        # inspector button, whose label is below the device selector.
        choices = [word for word in self.words if re.search(r"open rf? file", word["text"], re.I) and
                   word["left"] > win["X"] + win["Width"] * .65]
        if not choices:
            raise AssertionError(f"Missing RF file picker in the inspector: {self.words}")
        button = choices[0]
        command(self.helper, "click", round(button["left"] + button["width"] / 2), round(button["y"]))

    def open_rf_fixture(self, label, extension):
        self.open_rf()
        def file_row():
            return next((word for word in self.words if
                         word["text"].casefold().startswith(label.casefold()) and
                         word["text"].casefold().endswith("." + extension)), None)
        # Match the filename in the open panel. The workspace underneath can
        # also contain "Stereo" in an instrument title.
        def panel_open():
            return self.locate("Open", exact=True)
        self.wait("picker-" + label, "Open", ready=lambda: panel_open() and file_row())
        row = file_row()
        command(self.helper, "double-click", round(row["left"] + row["width"] / 2), round(row["y"]))
        self.wait("loaded-" + label, label, ready=lambda: not panel_open())
        command(self.helper, "front", self.process.pid)

    def dismiss_flyout(self, name, marker):
        # Use the empty part of the studio header outside its action controls.
        # A keyboard Escape can leave the flyout open or consume the next toolbar click on macOS.
        self.wait(name + "-outside", "QC Center")
        win = json.loads(command(self.helper, "window", self.process.pid))
        point = (round(win["X"] + win["Width"] * .78), self.locate("QC Center")[1])
        command(self.helper, "click", *point)
        deadline = time.monotonic() + 8
        while True:
            self.wait(name + "-closed", "QC Center")
            if not self.locate(marker, exact=True):
                return
            if time.monotonic() >= deadline:
                raise AssertionError(f"{marker} remained visible after dismissing {name}")
            command(self.helper, "click", *point)

    def rf_clock(self):
        return next((word for word in self.words if re.search(r"\d+:\d+:\d+.*?/", word["text"])), None)

    def rf_sample(self, total):
        # Vision can split the tooltip into several words or use thin spaces as group separators.
        text = " ".join(item["text"] for item in self.words)
        for match in re.finditer(r"(?<![\d:.,])(\d{1,3}(?:[,\s.]\d{3})*|\d+)\s*/\s*(\d[\d,\s.]*)\s+samples\b", text, re.I):
            position, count = (int(re.sub(r"\D", "", value)) for value in match.groups())
            if count == total and position <= total:
                return position
        return None

    def read_rf_cursor(self, name, total, *, field=None):
        # The disabled clock is already visible while the decoder is finding a field.
        # Its row moves when the field button returns. Hover only in the settled layout.
        def ready():
            return self.rf_clock() and (field is None or self.locate(field))
        for attempt in range(2):
            # A slider or keyboard tip can suppress the first clock tooltip. Leave the
            # clock and recheck the field and current bounds before entering it again.
            evidence = name if not attempt else name + "-retry"
            self.wait(evidence + "-clock", "Play", ready=ready)
            clock = self.rf_clock()
            x, y = round(clock["left"] + clock["width"] / 2), round(clock["y"])
            command(self.helper, "hover", x, y)
            try:
                self.wait(evidence, "samples", seconds=6, ready=lambda: self.rf_sample(total) is not None)
                return self.rf_sample(total)
            except WindowWaitTimeout:
                if attempt:
                    raise
            finally:
                command(self.helper, "hover", x, y - 90)

    def click_seek(self, fraction):
        self.wait("seek-clock", "Play")
        clock = self.rf_clock()
        image = self.shot("seek-track")
        cy, end = round(clock["y"]), round(clock["left"]) - 3
        # Follow both coloured and unfilled portions of the thin horizontal slider.
        # The wider thumb separates them by a few pixels.
        spans = []
        for y in range(max(5, cy - 20), min(image.height - 5, cy + 21)):
            xs = []
            for x in range(20, end):
                pixel = image.getpixel((x, y))
                if all(max(abs(c-d) for c, d in zip(pixel, image.getpixel((x, y+dy)))) > 20 for dy in (-5, 5)):
                    xs.append(x)
            start = 0
            for index in range(1, len(xs) + 1):
                if index == len(xs) or xs[index] - xs[index-1] > 18:
                    spans.append((xs[index-1] - xs[start], xs[start], y, xs[index-1]))
                    start = index
        width, left, y, right = max(spans)
        assert width > 80, "Could not locate the RF slider"
        x = round(left + fraction * (right-left))
        command(self.helper, "click", x, y)
        command(self.helper, "hover", x, y - 90)

    def frame_number(self):
        for item in self.words:
            if match := re.search(r"\bframe\s+([\d,]+|O)\b", item["text"], re.I):
                # Vision reads the zero in the first RF decoder update as a capital O.
                return 0 if match[1].upper() == "O" else int(match[1].replace(",", ""))
        for item in self.words:
            match = re.search(r"([\d,]+)\s+displayed|\bValid\s+([\d,]+)", item["text"], re.I)
            if match:
                return int((match[1] or match[2]).replace(",", ""))
        raise AssertionError(f"Cannot read the frame number: {self.words}")


def audio_rails(ui):
    # Vision can combine the Audio heading with its adjacent unit.
    # The preview HUD also starts with "Audio" and reports the PCM format.
    # Use the rightmost standalone meter heading, with or without its unit.
    title = max((word for word in ui.words if re.fullmatch(r"audio(?:\s+dBFS)?", word["text"].strip(), re.I)),
                key=lambda word: word["left"])
    footer = ui.locate("Start preview") or ui.locate("Stop preview")
    window = json.loads(command(ui.helper, "window", ui.process.pid))
    x, y = title["left"], title["y"]
    # The multichannel strip adds pair selectors below the -60 dB tick.
    # Use the painted dB scale to exclude their green selection border.
    ticks = {int(match[1]): word["y"] for word in ui.words if word["left"] > x and word["y"] > y
             and (match := re.fullmatch(r"[−–-](12|24|36|48|60)", word["text"]))}
    if 60 in ticks:
        bottom = ticks[60] + 3
    elif 48 in ticks and 36 in ticks:
        bottom = ticks[48] + (ticks[48] - ticks[36])
    else:
        bottom = min((word["y"] - 12 for word in ui.words if word["left"] >= x-4 and word["y"] > y+55
                      and re.fullmatch(r"[−+–-]?\d+\.\d+", word["text"])), default=footer[1]-72)
    return tuple(map(round, (x-3, y+32, window["X"]+window["Width"]-12, bottom)))


def verify_rf_file(ui, out, profile, files, endpoint):
    ui.wait("rf-source", "Test signal")
    source = min((word for word in ui.words if "test signal" in word["text"].casefold()),
                 key=lambda word: word["y"])
    command(ui.helper, "click", round(source["left"] + source["width"] / 2), round(source["y"]))
    ui.click("rf-source-list", "Baseband")
    samples = out / "Signals"
    samples.mkdir()
    # The native open panel can resolve Documents through the app's isolated
    # home or through the system file-picker service. Use the real picker in
    # either case and remove only the temporary fixtures created by this run.
    fixtures = [(create_carriers(samples), "Carrier"), (create_iq_steps(samples), "Quadrature")]
    for documents in {profile / "Documents", Path.home() / "Documents"}:
        documents.mkdir(exist_ok=True)
        for path, label in fixtures:
            fixture = files.enter_context(tempfile.NamedTemporaryFile(
                dir=documents, prefix=label + " ", suffix=" 0.128msps" + path.suffix))
            with path.open("rb") as source:
                shutil.copyfileobj(source, fixture)
            fixture.flush()
    ui.open_rf_fixture("Carrier", "s16")
    ui.inspector(False)
    ui.wait("rf-opened", "Paused")
    # The source flyout and the previous workspace also contain a Spectrum
    # caption. Select the layout on the loaded RF workspace after the picker.
    def frequency_axis():
        return any(re.search(r"\d\s*kHz", word["text"], re.I) for word in ui.words)
    # When returning from the system sheet, the first click can just activate
    # the window. Verify the rendered frequency scale before measuring it.
    for attempt in range(2):
        ui.click_layout("rf-spectrum", "Spectrum")
        try:
            ui.wait("rf-reading", "P-P", seconds=12, ready=frequency_axis)
            break
        except AssertionError:
            if attempt or not ui.locate("RF / Audio monitoring active"):
                raise
    top = ui.layout_option("Spectrum")[1] + 22
    clock = next(word for word in ui.words if re.search(r"\d+:\d+:\d+.*?/", word["text"]))
    bottom = round(clock["y"]) - 15
    bounds = json.loads(command(ui.helper, "window", ui.process.pid))
    left, width = bounds["X"], bounds["Width"]
    # RF-only uses one row for the input scope and 1.2 rows for the FFT.
    # Exclude the input trace when measuring the frequency of the painted carrier.
    plot = (round(left + 80), round(top + (bottom - top) / 2.2), round(left + width) - 12, bottom)

    def carrier(name, expected):
        return require_carrier(lambda: ui.shot(name), plot, expected)

    initial = carrier("rf-first-carrier", .25)
    ui.click("rf-play", "Play")
    ui.click("rf-pause", "Pause")
    ui.wait("rf-paused", "Paused")
    ui.click_seek(.65)
    moved = carrier("rf-second-carrier", .5)
    # The clock occupies the right side. Seek near the end, then let the
    # reader deliver its actual last sample and offer Replay.
    ui.click_seek(.93)
    ui.click("rf-play-to-end", "Play")
    ui.click("rf-end", "Replay")
    replay = carrier("rf-replayed", .25)
    ui.click("rf-stop", "Pause")
    ui.wait("rf-return-paused", "Paused")
    ui.open_rf_fixture("Quadrature", "cu8")
    ui.inspector(False)
    ui.wait("rf-iq-ready", "Paused")
    ui.click_layout("rf-select-oscilloscope", "Scopes")
    ui.wait("rf-iq-reading", "P-P")
    shot = ui.wait("iq-scope-axes", "Oscilloscope")
    scope_bounds = iq_canvas(shot, round(left + width * .23), round(left + width) - 24,
                             ui.locate("Oscilloscope")[1], bottom)
    iq_initial = require_iq_window(lambda: ui.shot("rf-iq-first"), scope_bounds, stepped=True)
    ui.click_seek(.68)
    iq_seek = require_iq_window(lambda: ui.shot("rf-iq-seek"), scope_bounds, stepped=False)
    # Open a 20 MSPS composite through the archived app's native picker.
    from array import array
    block = array("h", [3500]) * (640 * 625 * 2)
    for half in range(625 * 2):
        local = half % 625
        if local >= 15 and half % 2:
            continue
        start = half * 640
        width_samples = (546 if local // 5 == 1 else 47) if local < 15 else 94
        block[start:start + width_samples] = array("h", [-4000]) * width_samples
        if local >= 15:
            block[start + 210:start + 1200] = array("h", [12000 + 8 * local]) * 990
    for documents in {profile / "Documents", Path.home() / "Documents"}:
        fixture = files.enter_context(tempfile.NamedTemporaryFile(
            dir=documents, prefix="Composite ", suffix=" 20msps.s16"))
        for _ in range(1200):  # Leave time for Vision before pausing a running file.
            fixture.write(block)
        fixture.flush()
    ui.open_rf_fixture("Composite", "s16")
    ui.wait("rf-composite-path", "Composite")
    ui.inspector(False)
    ui.click_layout("rf-focus", "Focus")
    ui.wait("rf-cvbs-ready", "Paused")
    ui.click("rf-decoder", "RF only")
    ui.click("rf-cvbs", "CVBS", exact=True)
    ui.click("rf-std", "NTSC")
    ui.wait("rf-pal", "PAL", exact=True)
    command(ui.helper, "select-item", 1)
    ui.wait("rf-pal-selected", "PAL", ready=lambda: not ui.locate("NTSC"))
    ui.wait("rf-decoder-prepared", "Live frame", ready=lambda: ui.locate("Play") and ui.locate("PAL"))
    ui.click("rf-decoded-play", "Play")
    ui.wait("rf-decoded-first", "Frame")
    first = ui.frame_number()
    deadline = time.monotonic() + 15
    while True:
        ui.wait("rf-decoded-picture", "Frame")
        if ui.frame_number() > first + 2:
            break
        if time.monotonic() >= deadline:
            raise AssertionError("Decoded PAL picture did not advance")
    pictures = ui.frame_number()
    command(ui.helper, "click", *ui.locate("Pause"))
    total_samples = len(block) * 1200
    ui.wait("rf-paused-pair", "Paused", ready=lambda: ui.locate("Live frame") and ui.locate("Play"))
    paused = ui.read_rf_cursor("rf-paused-position", total_samples)
    # Choose a target away from the current thumb.
    fraction = .35 if paused < total_samples * .2 else .10
    ui.click_seek(fraction)
    ui.wait("rf-paused-seek", "Live frame", ready=lambda: ui.locate("Play"))
    target = ui.read_rf_cursor("rf-seek-position", total_samples)
    assert abs(target / total_samples - fraction) < .05 and target != paused, (target, fraction, paused)

    def step_field(forward):
        # The seek slider owns the arrow keys while focused. Click the field button beside Play.
        ui.wait("rf-field-controls", "Play")
        play_x, play_y = ui.locate("Play")
        command(ui.helper, "click", play_x + (97 if forward else 61), play_y)

    step_field(True)
    # A seek can land between fields. After stepping, the clock reports the exact field position.
    ui.wait("rf-first-field", "Field", ready=lambda: ui.locate("Field 1") or ui.locate("Field 2"))
    first_field = "Field 1" if ui.locate("Field 1") else "Field 2"
    next_field = "Field 2" if first_field == "Field 1" else "Field 1"
    anchor = ui.read_rf_cursor("rf-anchor", total_samples, field=first_field)
    assert abs(anchor - target) < 1_200_000, (anchor, target)
    step_field(True)
    following = ui.read_rf_cursor("rf-stepped", total_samples, field=next_field)
    assert abs(following - anchor - 400_000) < 2000, (anchor, following)
    ui.click("rf-options", "Decoder")
    ui.wait("rf-controls", "Decoder threads")
    ui.click("rf-active-crop", "Active")
    ui.click("rf-full-raster", "Full raster")
    ui.wait("rf-full-held", "Full raster")
    assert ui.locate("NTSC 480") is None, "NTSC crop option visible on PAL"
    ui.dismiss_flyout("rf-close-raster", "Decoder threads")
    assert ui.read_rf_cursor("rf-held-sample", total_samples, field=next_field) == following
    ui.click("rf-open-aspect", "Preview", exact=True)
    assert ui.locate("NTSC 480") is None
    ui.click("rf-aspect", "Auto")
    ui.click("rf-square", "Square pixels")
    ui.wait("rf-square-held", "Square pixels")
    ui.dismiss_flyout("rf-close-options", "Display aspect")
    assert ui.read_rf_cursor("rf-aspect-sample", total_samples, field=next_field) == following
    step_field(False)
    assert ui.read_rf_cursor("rf-inverse-sample", total_samples, field=first_field) == anchor
    ui.click("rf-pair", first_field)
    ui.wait("rf-weave", "Live frame", ready=lambda: not ui.locate("Field 1") and not ui.locate("Field 2"))
    ui.click_layout("rf-split", "Studio split")
    ui.wait("rf-enter-full", "Live frame", ready=lambda: ui.locate("Play") and
            ui.locate("Live frame")[1] + 50 < ui.locate("Play")[1])
    point = round(left + width * .53), ui.locate("Live frame")[1] + 55
    command(ui.helper, "double-click", *point)
    deadline = time.monotonic() + 8
    while True:
        ui.shot("rf-fullscreen")
        ui.words = json.loads(command(ui.helper, "ocr", ui.folder / "rf-fullscreen.png"))
        if not ui.locate("QC Center"):
            break
        if time.monotonic() >= deadline:
            raise AssertionError("Fullscreen retained the workspace header")
    command(ui.helper, "double-click", *point)
    ui.wait("rf-returned", "Studio split")
    (out / "rf-decode.json").write_text(json.dumps(dict(standard="PAL", first=first, last=pictures,
        anchor=anchor, nextField=following, squarePixelsHeld=True, split=True, fullscreenRoundTrip=True)))
    # The toolbar reappears during the native fullscreen exit animation.
    # Address the actual transport and observe the file advancing before pausing.
    ui.wait("rf-before-resume", "Frame", ready=lambda: ui.locate("Play"))
    paused_frame = ui.frame_number()
    deadline = time.monotonic() + 15
    while True:
        ui.wait("rf-resumed-picture", "Frame")
        if (pause := ui.locate("Pause")) and ui.frame_number() != paused_frame:
            command(ui.helper, "click", *pause)
            break
        if play := ui.locate("Play"):
            command(ui.helper, "click", *play)
        if time.monotonic() >= deadline:
            raise AssertionError(f"Playback did not resume after leaving fullscreen: {ui.words}")
        time.sleep(.3)
    ui.wait("rf-paused-after-resume", "Paused", ready=lambda: ui.locate("Play") and ui.locate("Live frame"))
    stereo = samples / "Stereo_RTL-1500000Hz_hifi_8.000msps.s16"
    stereo_fixture(stereo, durations=(9, 12, 20))
    for documents in {profile / "Documents", Path.home() / "Documents"}:
        alias = files.enter_context(tempfile.NamedTemporaryFile(
            dir=documents, prefix="Stereo ", suffix="_RTL-1500000Hz_hifi_8.000msps.s16"))
        with stereo.open("rb") as stream:
            shutil.copyfileobj(stream, alias)
        alias.flush()
    ui.open_rf_fixture("Stereo", "s16")
    ui.inspector(False)
    ui.wait("hifi-loaded", "Waiting")
    assert ui.locate("NTSC"), "Hi-Fi playback standard absent"
    def capture_listening():
        return json.loads((profile / "preferences.json").read_text(encoding="utf-8-sig")).get("AudioMonitorEnabled", False)
    ordinary_listening = capture_listening()
    ui.click("hifi-play", "Play")
    def stereo_output(stage, seconds=10):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            channels = read_pcm(endpoint)
            if [c["hz"] for c in channels] == [440, 660] and all(
                    c["amplitude"] > max(12, 2 * c["other_amplitude"]) for c in channels):
                return channels
        raise AssertionError(f"{stage}: decoded stereo missing on {endpoint}: {channels}")

    before = stereo_output("first lock")
    # Sample the endpoint while taking the screenshot. Vision can finish several seconds
    # after the frame it inspected, by which point the carriers may have returned.
    with ThreadPoolExecutor(max_workers=1) as audio:
        deadline = time.monotonic() + 23
        while True:
            reading = audio.submit(read_pcm, endpoint)
            ui.wait("hifi-gap", "Pause")
            quiet = reading.result()
            playhead = next((match for word in ui.words
                             if (match := re.search(r"00:00:(\d+(?:\.\d+)?)\s*/", word["text"]))), None)
            if (playhead and 9 <= float(playhead[1]) < 21 and ui.locate("Waiting")
                    and all(channel["rms"] <= 2 for channel in quiet)):
                break
            if time.monotonic() >= deadline:
                raise AssertionError(f"Missing simultaneous carrier loss and silent PCM: {ui.words}, {quiet}")
    after = stereo_output("relock", seconds=17)
    # Silence on the locked tone and its recovery prove that only listening changed.
    ui.audio_button("hifi-mute")
    muted = check_output(endpoint, (0, 0), (0, 0))
    if capture_listening() != ordinary_listening:
        raise AssertionError("RF mute changed the ordinary capture preference")
    ui.audio_button("hifi-unmute")
    stereo_output("unmuted RF")
    if capture_listening() != ordinary_listening:
        raise AssertionError("RF unmute changed the ordinary capture preference")
    ui.click("hifi-pause", "Pause")
    ui.wait("hifi-paused", "Waiting")
    (out / "rf-hifi-loopback.json").write_text(json.dumps(dict(before=before, gap=True, gapSeconds=float(playhead[1]), quiet=quiet, after=after, muted=muted), indent=2))
    ui.click("rf-return", "Baseband")
    ui.click("rf-return-test", "Test signal")
    (out / "rf-playback.json").write_text(json.dumps(
        dict(opened=initial, seek=moved, replay=replay, iq_initial=iq_initial, iq_seek=iq_seek), indent=2))


def set_output_folder(ui, clips, *, keep_open=False):
    # Finder opens the isolated home. Keep the destination here so the row
    # stays visible even when the evidence directory contains many screenshots.
    ui.inspector(True)
    ui.inspector_field("Output", "output-card")
    ui.click("browse-output", "Browse")
    ui.click("output-directory-row", clips.name, exact=True)
    ui.click("confirm-output-directory", "Open", exact=True)
    ui.wait("output-directory-selected", "Output", exact=True)
    if not keep_open:
        ui.inspector(False)


def record_two_clips(ui, out, overrides, receiver_pid, endpoint):
    clips = out / "home" / "clips"
    clips.mkdir()
    gate, entered = out / "pause-qc", out / "qc-entered"
    gate.touch()
    probe = overrides / "ffprobe"
    real_probe = shutil.which("ffprobe")
    assert real_probe
    # Hold a real post-recording QC in its probe stage until the second writer is active.
    probe.write_text("#!/bin/sh\n" +
                     f"if test -e {shlex.quote(str(gate))}; then\n"
                     f"touch {shlex.quote(str(entered))}\n"
                     f"while test -e {shlex.quote(str(gate))}; do sleep .1; done\nfi\n"
                     f'exec {shlex.quote(real_probe)} "$@"\n')
    probe.chmod(0o755)
    ui.listening(True, "default-speakers")
    initial = check_output(endpoint, (440, 660), (3277, 2333))
    (out / "default-output.json").write_text(json.dumps(initial))
    ui.header_icon("speaker-settings", 24)
    ui.click("speaker-devices", "System default")
    ui.click("speaker-pin-device", endpoint)
    ui.wait("speaker-pinned", endpoint)
    selection = out / "home/preferences.json"
    deadline = time.monotonic() + 8
    while json.loads(selection.read_text()).get("DeviceName") != endpoint:
        if time.monotonic() >= deadline:
            raise AssertionError("The settings page did not select the loopback endpoint")
        time.sleep(.1)
    # Persistence can finish before the native ComboBox dismisses its popup.
    # Send the back shortcut to the settings page once the other choice is gone.
    deadline = time.monotonic() + 12
    while True:
        ui.wait("speaker-picker-closed", endpoint)
        if not ui.locate("System default"):
            break
        if time.monotonic() >= deadline:
            raise AssertionError("The output picker retained its popup after selection")
    command(ui.helper, "settings-back")
    ui.listening(True, "open-pinned-speakers")
    saved_output = json.loads(selection.read_text())
    if saved_output["DeviceName"] != endpoint:
        raise AssertionError(("Navigating back changed the selected output", saved_output["DeviceName"]))
    playing = check_output(endpoint, (440, 660), (3277, 2333))
    ui.shot("speaker-playing")
    ui.click_layout("pcm-spectrum-view", "Spectrum")
    ui.wait("pcm-spectrum-heading", "Stereo spectrum")
    window = json.loads(command(ui.helper, "window", ui.process.pid))
    pcm_area = (round(window["X"]) + 16, ui.locate("Stereo spectrum")[1]+14,
                audio_rails(ui)[0]-12, ui.locate("Stop preview")[1]-56)

    def spectrum(name):
        deadline = time.monotonic() + 12
        while not (peaks := pcm_tone_peaks(ui.shot(name), pcm_area)):
            if time.monotonic() >= deadline:
                raise AssertionError("Both PCM carriers were not visible on " + name)
        return peaks

    pcm_playing = spectrum("pcm-spectrum-playing")
    ui.click_layout("pcm-to-split", "Studio split")
    set_output_folder(ui, clips)
    ui.click("start-first", "Start recording")
    ui.wait("first-active", "Stop recording")
    ui.click_layout("first-to-scopes", "Scopes")
    # Split also has a vectorscope, below its waveform. In Scopes it sits
    # beside the waveform on the same row as the two selectors.
    ui.wait("first-vectorscope", "Vectorscope", ready=lambda: (
        (code := ui.locate("Code")) and abs(code[1] - ui.locate("Vectorscope")[1]) < 28))
    assert ui.locate("Stop recording"), "Recording stopped during the layout switch"
    ui.click("stop-first", "Stop recording")
    deadline = time.monotonic() + 20
    while not entered.is_file():
        if time.monotonic() >= deadline:
            raise AssertionError("The first clip never reached background QC")
        time.sleep(.1)
    first = next(clips.glob("*.mov"))
    ui.click("start-second", "Start recording")
    ui.wait("second-during-qc", "Stop recording")
    assert gate.exists() and not first.with_suffix(".capture.json").exists()
    assert receiver_pid in ffmpeg_children(ui.process)
    ui.click_layout("second-to-split", "Studio split")
    ui.wait("second-preview", "Video locked")
    ui.listening(False, "speaker-during-record")
    muted = check_output(endpoint, (0, 0), (0, 0))
    ui.shot("speaker-muted")
    ui.click_layout("second-to-spectrum", "Spectrum")
    pcm_muted = spectrum("record-muted-spectrum")
    gate.unlink()
    ui.click("stop-second", "Stop recording")
    ui.click_layout("second-from-spectrum", "Studio split")
    ui.wait("preview-after-recording", "Video locked")
    assert receiver_pid in ffmpeg_children(ui.process)
    ui.click("show-qc", "QC Center")
    ui.wait("recorded-history", "Session QC history")
    deadline = time.monotonic() + 150
    while True:
        ui.wait("recorded-results", "Session QC history")
        movies = sorted(clips.glob("*.mov"))
        # The selected report and its history row can both say "QC passed".
        # Wait for the final result of each distinct recording.
        if (len(movies) == 2 and all(movie.with_suffix(".capture.json").is_file() for movie in movies)
                and sum("qc passed" in word["text"].casefold() for word in ui.words) >= 2):
            break
        if time.monotonic() >= deadline:
            raise AssertionError(f"Recorded clip results unavailable: {ui.words}")
        time.sleep(.3)
    assert movies[0] == first, movies
    checks = []
    for movie in movies:
        report = json.loads(movie.with_suffix(".capture.json").read_text(encoding="utf-8-sig"))
        assert Path(report["file"]) == movie
        capture, qc = report["capture"], report["qc"]
        video, audio = capture["expected"]["videoFrames"], capture["expected"]["audioSampleFrames"]
        assert qc["status"] == "Passed" and video > 0 and audio > 0
        assert (qc["decoded"]["videoFrames"], qc["decoded"]["audioSampleFrames"]) == (video, audio)
        assert capture["missingVideoFrames"] == capture["noInputFrames"] == 0
        assert Path(qc["artifacts"]["frameMd5"]).is_file() and Path(qc["artifacts"]["qcToolsReport"]).is_file()
        checks.append(dict(file=movie.name, frames=video, pcm_sample_frames=audio))
    # Select an actual history row by its timestamped subtitle.
    row = next(word for word in ui.words if re.search(r"\d{2}:\d{2}.*QC passed", word["text"], re.I))
    command(ui.helper, "click", round(row["left"] + row["width"] / 2), round(row["y"]))
    ui.wait("opened-recorded-report", "File QC passed")
    probe.unlink()
    ui.click("return-recorded", "Capture")
    ui.wait("returned-recorded", "Video locked")
    assert receiver_pid in ffmpeg_children(ui.process)
    return checks, dict(device=endpoint, playing=playing, muted=muted, pcm_spectrum=[pcm_playing, pcm_muted])


def record_encoded(ui, out, overrides, endpoint):
    clips = out / "home" / "clips"
    clips.mkdir()
    gate, entered = out / "pause-qc", out / "qc-entered"
    probe = overrides / "ffprobe"
    real_probe = shutil.which("ffprobe")
    assert real_probe
    # The finalizer also uses ffprobe. Hold only QcReports' full media inspection.
    probe.write_text("#!/bin/sh\n" +
                     'for arg in "$@"; do\n' +
                     f'  if test "$arg" = -show_program_version && test -e {shlex.quote(str(gate))}; then\n' +
                     f"    touch {shlex.quote(str(entered))}\n" +
                     f"    while test -e {shlex.quote(str(gate))}; do sleep .1; done\n" +
                     f'  fi\ndone\nexec {shlex.quote(real_probe)} "$@"\n')
    probe.chmod(0o755)

    def wait_for(description, predicate):
        deadline = time.monotonic() + 90
        while not predicate():
            if time.monotonic() > deadline:
                ui.shot("timeout")
                raise AssertionError(description)
            time.sleep(.1)

    ui.wait("initial-format", "Start recording")
    ui.click("scenario", "Normal")
    ui.click("multichannel", "8-ch")
    ui.click("raw-format", "Device original")
    ui.click("ffv1-choice", "Software encoding")
    ui.wait("ffv1-selected", "Video codec")
    set_output_folder(ui, clips)
    ui.click("start-preview", "Start preview")
    ui.click_layout("split", "Studio split")
    ui.wait("signal", "Video locked")
    receiver = ffmpeg_children(ui.process)
    assert len(receiver) == 1, receiver
    ui.listening(True, "encoded-speakers")
    playing = check_output(endpoint, (440, 660), (3277, 2333))
    clips_seen, after_stop = [], []
    gate.touch()
    try:
        for index in (1, 2):
            if index == 2:
                ui.inspector(True)
                ui.click("video-codec", "FFV1")
                ui.click("prores-profile", "ProRes 422 LT")
                # Wait for the video menu to close before hitting the audio selector.
                # The PCM meter remains visible even while the video menu covers the selector.
                ui.wait("audio-codec", "Audio codec")
                x, y = ui.locate("Audio codec")
                command(ui.helper, "click", x, y + 32)
                ui.click("aac-profile", "AAC-LC")
                ui.inspector(False)
            ui.click(f"start-clip-{index}", "Start recording", exact=True)
            ui.wait(f"active-{index}", "Stop recording")
            first_frame = ui.frame_number()
            if index == 2:
                wait_for("second encoder emitted no bytes", lambda: any(
                    path.stat().st_size > 0 for path in clips.glob("*.partial.mkv")))
                assert entered.exists() and not clips_seen[0].with_suffix(".capture.json").exists()
                gate.unlink()
            if index == 1:
                ui.click_layout("switch-scopes", "Scopes")
                ui.wait("recording-scopes", "Vectorscope")
                ui.listening(False, "mute-during-recording")
                ui.audio_button("change-monitor", menu=True)
                muted = check_output(endpoint, (0, 0), (0, 0))
                ui.click("monitor-pairs", "1-2")
                ui.click("choose-silent-pair", "7-8")
                ui.wait("selected-silent-pair", "7-8")
                ui.dismiss_flyout("silent-pair", "Local audio monitor")
            else:
                ui.click_layout("switch-spectrum", "Spectrum")
                ui.wait("recording-spectrum", "Stereo spectrum")
            # A complete 6-second interval contains active samples on every
            # modulated carrier, even when recording begins in its quiet phase.
            deadline = time.monotonic() + 35
            while True:
                ui.wait(f"writing-{index}", "Stop recording")
                if ui.frame_number() >= first_frame + 190:
                    break
                if time.monotonic() >= deadline:
                    raise AssertionError("Frame counter stopped during encoding")
            command(ui.helper, "click", *ui.locate("Stop recording"))
            wait_for("encoding report did not follow publication",
                     lambda: len(list(clips.glob("*.encoding.json"))) == index)
            published = {Path(str(path).removesuffix(".encoding.json")) for path in clips.glob("*.encoding.json")}
            media, = published.difference(clips_seen)
            clips_seen.append(media)
            if index == 1:
                wait_for("first recording did not enter QC", entered.exists)
                ui.audio_button("restore-monitor", menu=True)
                ui.click("restore-pairs", "7-8")
                ui.click("choose-live-pair", "1-2")
                ui.wait("selected-live-pair", "1-2")
                ui.dismiss_flyout("live-pair", "Local audio monitor")
            ui.click_layout(f"return-split-{index}", "Studio split")
            image = ui.wait(f"published-{index}", "Video locked")
            before = ui.frame_number()
            ui.wait(f"live-{index}", "Video locked")
            after = ui.frame_number()
            assert after > before and receiver[0] in ffmpeg_children(ui.process), (before, after, receiver)
            rails = audio_rails(ui)
            levels = rail_lengths(image, rails)
            assert len(levels) >= 2 and levels[0] > levels[1] > 20, (levels, rails)
            after_stop.append(dict(before=before, after=after, meter_lengths=levels))
        wait_for("both clips must finish background QC", lambda: all(
            path.with_suffix(".capture.json").is_file() for path in clips_seen))
        checks = [check_clip(path, prores=index == 1) for index, path in enumerate(clips_seen)]
        result = dict(clips=checks, after_stop=after_stop, first_qc_held=True, playing=playing, muted=muted)
        (out / "verified.json").write_text(json.dumps(result, indent=2))
        print(result, flush=True)
    finally:
        gate.unlink(missing_ok=True)
    ui.click("stop-preview", "Stop preview")
    ui.wait("stopped", "Idle")


def choose_receiver(ui, option):
    ui.wait("receiver-source", "Test signal")
    source = min((word for word in ui.words if "test signal" in word["text"].casefold()),
                 key=lambda word: word["y"])
    command(ui.helper, "click", round(source["left"] + source["width"] / 2), round(source["y"]))
    ui.click("receiver-module", "Baseband")
    ui.inspector(True)
    ui.click("receiver-source-kind", "File playback")
    ui.click("receiver-list", option)


def next_saved_report(folder, pattern, previous):
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        paths = set(folder.glob(pattern)) - previous
        if len(paths) > 1:
            raise AssertionError(f"Unexpected extra recordings: {paths}")
        if paths:
            path, = paths
            try:
                report = json.loads(path.read_bytes())
            except (OSError, ValueError):
                pass  # The writer may still be publishing the sidecar.
            else:
                return path, report
        time.sleep(.1)
    raise AssertionError(f"No completed {pattern} in {folder}")


def verify_rtl_receiver(ui, out):
    choose_receiver(ui, "RTL fixture")
    ui.wait("receiver-ready", "R828D")
    clips = out / "home" / "clips"
    clips.mkdir()
    set_output_folder(ui, clips)

    def received(name):
        ui.wait(name, "Receiving")
        text = " ".join(w["text"] for w in ui.words)
        m = re.search(r"\bReceiving\W+([0-9]+(?:[, .][0-9]{3})*)", text, re.I)
        if not m:
            raise AssertionError(f"Missing live I/Q count: {text}")
        return int(re.sub(r"\D", "", m[1]))

    results = []
    files = set()
    for i in (0, 1, 2):
        if i == 1:
            ui.click("receiver-start", "Start preview")
            ui.wait("receiver-live", "Receiving")
        ui.click(f"record-{i}", "Record")
        ui.wait(f"recording-{i}", "Stop recording")
        if i:
            label = "Scopes" if i == 1 else "Spectrum"
            ui.click_layout(f"instrument-list-{i}", label)
            ui.wait(f"display-{i}", label)
        else:
            received("direct-rtl-samples")
        ui.click(f"stop-{i}", "Stop recording")
        report_path, report = next_saved_report(clips, "*.cu8.json", files)
        growth = 0
        if i:
            stopped = received(f"still-live-{i}")
            for attempt in range(8):
                growth = received(f"after-stop-{i}") - stopped
                if growth > 0:
                    break
            assert growth > 0
        else:
            ui.wait("direct-rtl-stopped", "Stopped")
        files.add(report_path)
        media = report_path.with_suffix("")
        count = report["WrittenIqPairs"]
        assert count == report["AcceptedIqPairs"] == report["ReceivedIqPairs"] and count > 0
        assert report["DeviceDroppedIqPairs"] is None and report["Error"] is None and report["QueueOverflows"] == 0
        assert media.stat().st_size == count * 2
        tone = bytes((192, 128, 128, 192, 64, 128, 128, 64))
        with media.open("rb") as f:
            while block := f.read(1024 * 1024):
                assert block == tone * (len(block) // len(tone))
        results.append(dict(file=media.name, report=report, after_stop=growth))
    ui.click("receiver-stop", "Stop preview")
    ui.wait("receiver-stopped", "Stopped")
    x, y = ui.inspector_field("Recording format", "iq-recording-format")
    command(ui.helper, "click", x, y + 24)
    ui.click("iq-select-flac", "FLAC", exact=True)
    ui.inspector(False)
    ui.click("receiver-reopen", "Start preview")
    ui.wait("receiver-reopened", "Receiving")
    ui.click("iq-flac-start", "Record")
    ui.wait("iq-flac-recording", "Stop recording")
    received("iq-flac-live")
    ui.click("iq-flac-stop", "Stop recording")
    iq_report, report = next_saved_report(clips, "*_IQ_*.flac.json", set())
    verify_iq_flac(iq_report.with_suffix(""), fixture=True)
    results.append(dict(file=iq_report.with_suffix("").name, report=report))
    ui.click("receiver-close", "Stop preview")
    ui.wait("receiver-closed", "Stopped")
    x, y = ui.inspector_field("Capture mode", "rtl-recording-mode")
    command(ui.helper, "click", x, y + 24)
    ui.click("rtl-hifi-mode", "Hi-Fi RF")
    for name, extension in (("FLAC", ".flac"), ("RAW", ".s16")):
        if name == "RAW":
            x, y = ui.inspector_field("Recording format", "rtl-format")
            command(ui.helper, "click", x, y + 24)
            ui.click("rtl-raw", "RAW")
        ui.inspector(False)
        ui.click("rtl-hifi-preview-" + name, "Start preview")
        ui.wait("rtl-hifi-input-" + name, "Receiving")
        ui.click("rtl-hifi-record-" + name, "Record RF")
        ui.wait("rtl-hifi-active-" + name, "Stop recording")
        ui.click("rtl-hifi-stop-" + name, "Stop recording")
        report_path, report = next_saved_report(clips, "*_hifi_rf_*" + extension + ".json", set())
        media = report_path.with_suffix("")
        pairs = report["ReceivedIqPairs"]
        count = (pairs * 8000000 + 1023999) // 1024000
        assert pairs > 0 and pairs == report["AcceptedIqPairs"] and report["Error"] is None
        assert count == report["ConvertedRfSamples"] == report["WrittenRfSamples"]
        assert report["QueueOverflows"] == 0 and report["DeviceDroppedIqPairs"] is None
        if name == "FLAC":
            with tempfile.TemporaryFile() as pcm:
                subprocess.run(["ffmpeg", "-v", "error", "-xerror", "-i", media, "-f", "s16le", "-"],
                               stdout=pcm, check=True)
                assert pcm.tell() == count * 2
        else:
            assert media.stat().st_size == count * 2
        ui.click("rtl-hifi-close-" + name, "Stop preview")
        ui.wait("rtl-hifi-closed-" + name, "Stopped")
        results.append(dict(file=media.name, report=report))
    (out / "rtl-window.json").write_text(json.dumps(results, indent=2))


def verify_domesday(ui, out):
    from domesday.window import check_files
    choose_receiver(ui, "Domesday Duplicator")
    ui.wait("ddd-ready", "3.2.0")
    ui.click("ddd-test", "FPGA test")
    clips = out / "home" / "clips"
    clips.mkdir()
    ui.inspector_field("Output", "ddd-folder")
    set_output_folder(ui, clips, keep_open=True)
    win = json.loads(command(ui.helper, "window", ui.process.pid))
    command(ui.helper, "scroll", round(win["X"] + win["Width"] - 110),
            round(win["Y"] + win["Height"] * .65), -1200)
    ui.wait("ddd-capacity", "GiB")
    ui.inspector(False)
    ui.click("ddd-direct-record", "Record RF")
    ui.wait("ddd-direct-live", "Receiving")
    ui.click("ddd-direct-stop", "Stop recording")
    ui.wait("ddd-direct-stopped", "Stopped")
    deadline = time.monotonic() + 60
    while not list(clips.glob("*.flac")) and time.monotonic() < deadline:
        time.sleep(.1)
    direct, = clips.glob("*.flac")
    check_files([direct], direct=True)
    ui.click("ddd-preview", "Start preview")
    after = []
    for index in (1, 2):
        ui.click(f"ddd-record-{index}", "Record RF")
        ui.wait(f"ddd-active-{index}", "Stop recording")
        ui.click_layout(f"ddd-display-{index}", "Scopes" if index == 1 else "Spectrum")
        ui.click(f"ddd-stop-{index}", "Stop recording")
        ui.wait(f"ddd-live-{index}", "Receiving")
        def samples():
            line = " ".join(w["text"] for w in ui.words)
            match = re.search(r"Receiving\W+([0-9]+(?:[, .][0-9]{3})*)", line, re.I)
            assert match, line
            return int(re.sub(r"\D", "", match[1]))
        before = samples()
        ui.wait(f"ddd-after-{index}", "Receiving")
        after.append(samples() - before)
    deadline = time.monotonic() + 60
    while len(list(clips.glob("*.flac"))) < 3 and time.monotonic() < deadline:
        time.sleep(.1)
    paths = [path for path in clips.glob("*.flac") if path != direct]
    check_files(paths)
    assert min(after) > 0
    ui.click("ddd-release", "Stop preview")
    ui.wait("ddd-stopped", "Stopped")
    ui.click("ddd-qc", "QC Center")
    def history_tags():
        header = ui.locate("Session QC history")
        return [word for word in ui.words if word["text"].strip().upper() == "FLAC"
                and header and word["left"] > header[0] and word["y"] > header[1]]
    ui.wait("ddd-history-report", "Session QC history", ready=lambda: len(history_tags()) == 3)
    row = min(history_tags(), key=lambda word: word["y"])
    command(ui.helper, "click", round(row["left"] + row["width"] / 2), round(row["y"]))
    ui.wait("ddd-file-check", "ramp verified")
    (out / "ddd-window.json").write_text(json.dumps(dict(direct=direct.name, paths=[p.name for p in paths], afterStop=after)))


def qc_fixture_row(words, label, filename):
    # Finder's list separator can appear as a trailing vertical bar in Vision.
    pattern = re.compile(r"^[^\w]*" + re.escape(label) + r"[\W_].*" +
                         re.escape(Path(filename).suffix) + r"\s*\|?$", re.I)
    return next((word for word in words if pattern.search(word["text"].strip())), None)


def check_configuration(ui, profile, preferences):
    # Exercise the restored .app through the native open panel and the real XAML selectors.
    fixtures = ui.folder / "fixtures"
    create_fixtures(fixtures)
    cases = [("clean.mov", "Baseline", "File QC passed"),
             ("continuity.ts", "Continuity", "TS transport warnings"),
             ("truncated.dv", "Truncated", "DV structure check failed")]
    ui.click("configuration-qc", "QC Center")
    for filename, label, title in cases:
        # Finder can resolve Documents against the app home or the account home.
        # Present one fixture at a time so a delayed Finder sort cannot move the row under the pointer.
        with ExitStack() as files:
            for documents in {profile / "Documents", Path.home() / "Documents"}:
                documents.mkdir(exist_ok=True)
                fixture = files.enter_context(tempfile.NamedTemporaryFile(
                    dir=documents, prefix=label + " ", suffix=Path(filename).suffix))
                fixture.write((fixtures / filename).read_bytes())
                fixture.flush()
            ui.click(label + "-pick", "Check MOV")
            def file_row():
                return qc_fixture_row(ui.words, label, filename)
            ui.wait(label + "-file", "Open", exact=True, ready=file_row)
            # Confirm the selection with the keyboard. A second mouse click can reach
            # the underlying Check MOV button as AppKit dismisses the sheet.
            row = file_row()
            command(ui.helper, "click", round(row["left"] + row["width"] / 2), round(row["y"]))
            command(ui.helper, "return")
            ui.wait(label + "-report", title, ready=lambda: not ui.locate("Cancel", exact=True)
                    and any(label.casefold() in word["text"].casefold() for word in ui.words))

    ui.header_icon("configuration-settings", 24)

    def saved(key, expected):
        deadline = time.monotonic() + 8
        while time.monotonic() < deadline:
            if json.loads(preferences.read_text(encoding="utf-8-sig")).get(key) == expected:
                return
            time.sleep(.05)
        raise AssertionError((key, expected, preferences.read_text()))

    for before, after, value in [("Dark Studio", "Use system setting", "System"),
                                 ("Use system setting", "Light Studio", "Light"),
                                 ("Light Studio", "Dark Studio", "Dark")]:
        ui.wait(value + "-menu", before, exact=True)
        if not ui.locate(after, exact=True):
            command(ui.helper, "click", *ui.locate(before, exact=True))
        ui.click(value + "-choice", after, exact=True)
        saved("Theme", value)
        deadline = time.monotonic() + 8
        while True:
            ui.wait(value + "-applied", after)
            if not ui.locate(before, exact=True):
                break
            if time.monotonic() >= deadline:
                raise AssertionError("Theme selector remained expanded: " + value)
            time.sleep(.1)

    # Language captions change with the selection. Click the center of the same
    # arranged combo, using its keyboard selection to exercise every language.
    ui.wait("language-choices", "English")
    point = ui.locate("English")
    for language in ("zh-Hans", "zh-Hant", "ja", "en"):
        command(ui.helper, "click", *point)
        # Re-anchor the open popup to the selected row. Screen layout and
        # pointer focus can change when the previous selection relocalizes the page.
        ui.wait("language-popup", "English", exact=True)
        command(ui.helper, "select-item", ["en", "zh-Hans", "zh-Hant", "ja"].index(language))
        saved("LanguageOverride", language)
        ui.shot("configuration-" + language)
    command(ui.helper, "settings-back")
    ui.wait("report-after-settings", "DV structure check failed")
    (ui.folder / "verified.json").write_text(json.dumps({
        "reports": {name: title for name, _, title in cases},
        "themes": ["System", "Light", "Dark"], "languages": ["en", "zh-Hans", "zh-Hant", "ja"]}))


def main(endpoint):
    app, out = (Path(p).resolve() for p in sys.argv[1:3])
    out.mkdir(parents=True, exist_ok=True)
    command("swiftc", Path(__file__).with_name("monitor_controls.swift"), "-o", out / "controls")
    executable = plistlib.loads((app / "Contents/Info.plist").read_bytes())["CFBundleExecutable"]
    overrides = out / "tools"
    overrides.mkdir(exist_ok=True)
    failed_filter = overrides / "ffmpeg"
    failed_filter.unlink(missing_ok=True)
    # Give the window its own preferences on repeat runs, including Foundation home-directory lookups.
    profile = out / "home"
    profile.mkdir()
    preferences = profile / "preferences.json"
    settings = {"Theme": "Dark", "LanguageOverride": "en"}
    if "--ddd" in sys.argv[3:]:
        settings["RecordingLabel"] = "Side:03"
    if "--rtl" in sys.argv[3:]:
        settings["Rf"] = {"RtlModeIndex": 1, "FormatIndex": 1}  # Start with raw I/Q.
    preferences.write_text(json.dumps(settings))
    env = dict(os.environ, PATH=str(overrides) + os.pathsep + os.environ["PATH"],
               HOME=str(profile), CFFIXED_USER_HOME=str(profile), CAPTURERACK_UNO_PREFERENCES=str(preferences))
    with (out / "app.log").open("wb") as log:
        process = subprocess.Popen([app / "Contents/MacOS" / executable], env=env, stdout=log,
                                   stderr=subprocess.STDOUT, start_new_session=True)
    ui = Desktop(out, process)
    try:
        time.sleep(1)
        command(ui.helper, "front", process.pid)
        ui.wait("startup", "Capture")
        command(ui.helper, "fit-window", process.pid)
        ui.wait("startup-capture", "Start preview")
        bounds = json.loads(command(ui.helper, "window", process.pid))
        print("Acceptance window bounds:", bounds, flush=True)
        # On a cold start AppKit can consume the first click just to activate the window.
        # Use its native title bar before sending a command to a XAML control.
        command(ui.helper, "click", round(bounds["X"] + bounds["Width"] / 2), round(bounds["Y"] + 14))
        ui.wait("source-ready", "Test signal",
                ready=lambda: command(ui.helper, "frontmost") == str(process.pid))
        mode = sys.argv[3:4]
        if mode in (["--configuration"], ["--rf"], ["--encoded"], ["--rtl"], ["--ddd"]):
            if mode == ["--configuration"]:
                ui.open_sources("decklink-sources", "Test signal")
                ui.click("select-decklink", "Blackmagic DeckLink")
                ui.inspector(False)
                ui.wait("decklink-driver", "Desktop Video")
                ui.inspector(True)
                ui.click("decklink-refresh", "Refresh")
                ui.wait("decklink-routing", "Video source")
                ui.inspector(False)
                ui.wait("decklink-refreshed", "Desktop Video")
                ui.click("leave-decklink", "Return to test signal")
                # Exercise the distribution's real AVFoundation bridge without asking the runner for permission.
                ui.open_sources("camera-sources", "Test signal")
                ui.click("choose-avfoundation", "AVFoundation camera")
                ui.inspector(True)
                ui.wait("camera-discovered", "Refresh", ready=lambda: any(ui.locate(label) for label in
                        ("Choose Refresh", "Privacy", "restricted", "No video capture devices", "Frame rate")))
                check_configuration(ui, profile, preferences)
            elif mode == ["--rf"]:
                with ExitStack() as rf_files:
                    verify_rf_file(ui, out, profile, rf_files, endpoint)
            elif mode == ["--rtl"]:
                verify_rtl_receiver(ui, out)
            elif mode == ["--ddd"]:
                verify_domesday(ui, out)
            else:
                record_encoded(ui, out, overrides, endpoint)
            bounds = json.loads(command(ui.helper, "window", ui.process.pid))
            command(ui.helper, "click", round(bounds["X"]) + 14, round(bounds["Y"]) + 14)
            assert ui.process.wait(timeout=15) == 0
            return
        if mode != ["--test-signal"]:
            with ExitStack() as rf_files:
                verify_rf_file(ui, out, profile, rf_files, endpoint)
        ui.click_layout("select-focus", "Focus")
        ui.wait("stopped", "Start preview")
        # The placeholder button moves when switching layouts. The transport
        # command below the picture stays in the footer throughout.
        start = max((word for word in ui.words if word["text"].strip().casefold().endswith("start preview")),
                    key=lambda word: word["y"])
        command(ui.helper, "click", round(start["left"] + start["width"] / 2), round(start["y"]))
        focus = ui.wait("focus", "Signal present", 45)
        frame1 = ui.frame_number()
        bounds = json.loads(command(ui.helper, "window", process.pid))
        left = max(0, int(bounds["X"]))
        right = min(focus.width, int(bounds["X"] + bounds["Width"]))
        rails = audio_rails(ui)
        plot_bottom = ui.locate("Stop preview")[1] - 50
        right = rails[0] - 8
        y = (plot_bottom + ui.locate("Focus")[1]) // 2
        assert chart_span(focus, y, left, right), "Incorrect focus colour bars"
        original_workers = ffmpeg_children(process)
        assert original_workers, "No active FFmpeg filter"
        assert set(original_workers) <= set(ffmpeg_children(process, whole_group=True))
        ui.click_layout("layout", "Studio split")
        first = ui.wait("split", "Vectorscope")
        frame2 = ui.frame_number()
        _, wave_y = ui.locate("Code")
        y = (ui.locate("Focus")[1] + wave_y) // 2
        start, end = chart_span(first, y, left, right) or (0, 0)
        assert frame2 > frame1 and end - start > 80, (frame1, frame2, start, end)
        meters = rail_lengths(first, rails)
        assert len(meters) == 2 and meters[0] > meters[1] > (rails[3]-rails[1]) / 5, meters
        _, wave_y = ui.locate("Code")
        wave_bounds = (left+20, wave_y+20, round(left+(right-left)*.53), plot_bottom-16)
        deadline = time.monotonic() + 10
        while (traces := trace_pixels(first, wave_bounds)) <= 25:
            if time.monotonic() >= deadline:
                raise AssertionError(f"No luma trace found: {traces} bright green pixels")
            first = ui.shot("split-ready")
        digits = (round(start + (end-start)*.30), y, round(start + (end-start)*.70), wave_y-20)
        deadline = time.monotonic() + 8
        while not ImageChops.difference(first.crop(digits), ui.shot("next-frame").crop(digits)).getbbox():
            if time.monotonic() > deadline:
                raise AssertionError("Decoded picture stayed frozen while running")
        ui.click_layout("standalone-scopes", "Scopes")
        # In Scopes the instruments move up to occupy the picture row.
        deadline = time.monotonic() + 10
        while True:
            ui.wait("scope-controls", "Vectorscope")
            wave = ui.locate("Code")
            if wave and wave[1] < y and abs(ui.locate("Vectorscope")[1] - wave[1]) < 28:
                break
            if time.monotonic() >= deadline:
                raise AssertionError("Standalone waveform and vectorscope headers did not become adjacent")
        _, scale_y = ui.locate("Code")
        ui.click("select-parade", "RGB", exact=True)
        ui.click("select-ire", "IRE", exact=True)
        # Read the scale on the actual instrument. macOS may store app
        # preferences outside the temporary HOME used by the test process.
        # The 100 IRE tick touches the plot border and Vision can omit it.
        # The 25 and 50 IRE ticks must share the waveform axis in ascending order.
        current = ui.wait("parade-ire", "RGB parade")
        # The tick glyphs are eight points high. Give Vision a crop around each
        # mark so its full-screen minimum text size cannot exclude the scale.
        axis_top = scale_y + 22
        axis_height = plot_bottom - 12 - axis_top
        def read_ire_ticks(frame):
            values = []
            for value, fraction in ((50, .5), (25, .75)):
                cy = round(axis_top + fraction * axis_height)
                area = (left + 35, cy - 23, left + 87, cy + 23)
                path = out / f"parade-ire-{value}.png"
                frame.crop(area).resize((208, 184), Image.Resampling.LANCZOS).save(path)
                words = json.loads(command(ui.helper, "ocr", path))
                values.append([int(n) for word in words for n in re.findall(r"\b\d+\b", word["text"])])
            return values

        deadline = time.monotonic() + 12
        while True:
            middle_labels, lower_labels = read_ire_ticks(current)
            if 50 in middle_labels and 25 in lower_labels:
                break
            if time.monotonic() >= deadline:
                raise AssertionError(("IRE axis did not update", middle_labels, lower_labels))
            # The RGB title can repaint before the scale. Re-selecting the
            # same IRE segment is idempotent when the old code ticks remain.
            if 128 in middle_labels:
                ui.click("apply-ire", "IRE", exact=True)
            current = ui.shot("parade-ire")
        plot_top = max(ui.locate("Vectorscope")[1], scale_y) + 25
        middle = (left + right) // 2
        wave_bounds = (left+20, plot_top, middle-8, plot_bottom-24)
        vector_bounds = (middle+8, plot_top, right-24, plot_bottom-24)
        deadline = time.monotonic() + 10
        while min(parade_traces(current, wave_bounds)) <= 10 or chroma_points(current, vector_bounds) < 2:
            if time.monotonic() > deadline:
                raise AssertionError("RGB parade or vectorscope did not render the test bars")
            current = ui.shot("rgb-and-chroma")
        assert not chart_span(current, y, left, right)
        assert ffmpeg_children(process) == original_workers
        # Vision can omit the prime on the narrow Y selector. It is the
        # segment immediately before RGB in the shared two-button group.
        rgb_x, rgb_y = ui.locate("RGB", exact=True)
        command(ui.helper, "click", rgb_x - 31, rgb_y)
        ui.click("select-code", "Code", exact=True)
        ui.click_layout("restore-split", "Studio split")
        recordings, speakers = record_two_clips(ui, out, overrides, original_workers[0], endpoint)
        ui.click("to-qc", "QC Center")
        ui.wait("qc-active", "Check MOV")
        ui.click("return", "Capture")
        resumed = ui.wait("resumed", "Video locked")
        frame3 = ui.frame_number()
        assert frame3 > frame2 and ui.locate("Vectorscope"), (frame2, frame3, ui.words)
        assert ffmpeg_children(process) == original_workers, "Navigation reopened the preview worker"
        ui.click("stop", "Stop preview")
        blank = ui.wait("idle", "Idle")
        assert not chart_span(blank, y, left, right) and not rail_lengths(blank, rails)
        assert not ffmpeg_children(process), "Stopped preview retained its FFmpeg worker"
        # This run starts a filter that exits immediately. The picture and its input state
        # stay live while the screen tells the operator the deinterlacing fallback occurred.
        failed_filter.write_text("#!/bin/sh\nexit 1\n")
        failed_filter.chmod(0o755)
        ui.click("start-fallback", "Start preview")
        fallback = ui.wait("filter-error", "BWDIF")
        assert chart_span(fallback, y, left, right), "Interlaced fallback lost the colour bars"
        ui.wait("filter-fallback-input", "Video locked")
        ui.click("stop-fallback", "Stop preview")
        ui.wait("fallback-stopped", "Idle")
        assert not ui.locate("BWDIF")
        failed_filter.unlink()
        ui.inspector(True)
        ui.click("scenario", "Normal")
        ui.click("fault-menu", "Timing faults")
        ui.inspector(False)
        ui.click("restart", "Start preview")
        ui.wait("fault-active", "Video locked")
        assert not ui.locate("BWDIF")
        # Capture the brief programmed loss without waiting for OCR between screen captures.
        states = []
        for target, name in [(False, "loss"), (True, "relock")]:
            deadline = time.monotonic() + 35
            while time.monotonic() < deadline:
                sample = ui.shot(name)
                if bool(chart_span(sample, y, left, right)) == target:
                    ui.words = json.loads(command(ui.helper, "ocr", out / f"{name}.png"))
                    if ui.locate("Video locked" if target else "No input signal"):
                        states.append(ui.frame_number())
                        break
            else:
                raise AssertionError(f"Missing {name}")
        assert states[1] > states[0], states
        ui.click_layout("signal-events", "Events")
        ui.wait("signal-gap", "gap")
        ui.wait("signal-recovery", "restored")
        # Timing faults tear down the filter at each loss. OCR runs after
        # capturing the relock image and can finish during the next loss.
        deadline = time.monotonic() + 10
        while not (child_pids := ffmpeg_children(process)):
            if time.monotonic() >= deadline:
                raise AssertionError("No deinterlacing worker returned after signal recovery")
            time.sleep(.1)
        assert set(original_workers).isdisjoint(child_pids), "Restart reused a previous FFmpeg process"
        ui.click("record-before-close", "Start recording")
        ui.wait("active-close", "Stop recording")
        command(ui.helper, "click", left + 14, round(bounds["Y"]) + 14)  # Native close button.
        process.wait(timeout=15)
        assert process.returncode == 0, process.returncode
        # A further gap during recording can replace the worker we observed.
        # The dedicated process group also finds a replacement orphaned by exit.
        deadline = time.monotonic() + 5
        while survivors := ffmpeg_children(process, whole_group=True):
            if time.monotonic() >= deadline:
                raise AssertionError(f"FFmpeg processes survived window close: {survivors}")
            time.sleep(.1)
        saved = {clip["file"] for clip in recordings}
        closed, = [movie for movie in (out / "home" / "clips").glob("*.mov") if movie.name not in saved]
        report = json.loads(closed.with_suffix(".capture.json").read_text(encoding="utf-8-sig"))
        expected, qc = report["capture"]["expected"], report["qc"]
        written = expected["videoFrames"]
        decoded = command("ffprobe", "-v", "error", "-select_streams", "v:0", "-count_frames", "-show_entries",
                          "stream=nb_read_frames", "-of", "json", closed)
        counted = int(json.loads(decoded)["streams"][0]["nb_read_frames"])
        assert qc["status"] == "Passed", qc
        assert counted == qc["decoded"]["videoFrames"] == written > 0, (counted, qc, expected)
        assert qc["decoded"]["audioSampleFrames"] == expected["audioSampleFrames"] > 0, (qc, expected)
        assert not list(closed.parent.glob("*.partial"))
        result = dict(frames=[frame1, frame2, frame3], meter_lengths=meters, waveform_pixels=traces,
                      parade_pixels=parade_traces(current, wave_bounds), chroma_pixels=chroma_points(current, vector_bounds),
                      loss_and_relock=states, deinterlacing_fallback="displayed and cleared", released_workers=child_pids,
                      recordings=recordings, speaker=speakers, active_close=dict(file=closed.name, frames=written, qc=qc["status"]))
        (out / "results.json").write_text(json.dumps(result, indent=2))
        print(result)
    finally:
        if process.poll() is None:
            ui.shot("last-screen")
            process.terminate()
            process.wait(timeout=8)
        print((out / "app.log").read_text(errors="replace")[-2500:])


if __name__ == "__main__":
    with test_outputs() as (endpoint, _):
        main(endpoint)
