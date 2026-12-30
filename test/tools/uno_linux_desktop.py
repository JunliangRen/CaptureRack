"""Drive the published Uno app with X11 pointer/keyboard input in an isolated Xvfb/DBus session."""

import argparse
import csv
import io
import json
import os
import re
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import time
from contextlib import ExitStack, contextmanager

from PIL import Image, ImageChops, ImageOps
from uno_monitor_pixels import chart_span, chroma_points, rail_lengths, parade_traces, pcm_tone_peaks, trace_pixels
from verify_test_signal_movies import inspect_clip
from uno_rf_playback import create_carriers, create_iq_steps, require_carrier, require_iq_window
from speaker.verify_loopback import check_output, test_outputs

import gi
gi.require_version("Atspi", "2.0")
from gi.repository import Atspi, GLib


def command(*args):
    env = dict(os.environ, OMP_THREAD_LIMIT="1") if args[0] == "tesseract" else None
    return subprocess.check_output(list(map(str, args)), text=True, env=env, timeout=10).strip()


def mouse(*args):
    return command("xdotool", *args)


def active_window():
    # X11 can briefly have no active window while the GTK portal maps its picker.
    result = subprocess.run(["xdotool", "getactivewindow"], text=True, capture_output=True, timeout=10)
    return result.stdout.strip() if result.returncode == 0 else None


def wait(description, probe, seconds=20):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        value = probe()
        if value:
            return value
        time.sleep(0.15)
    raise RuntimeError("Timed out waiting for " + description)


def window(title):
    result = subprocess.run(["xdotool", "search", "--onlyvisible", "--name", "^" + title + "$"],
                            capture_output=True, text=True, check=False)
    return result.stdout.splitlines()[0] if result.stdout else None


@contextmanager
def process(args, *, env=None):
    child = subprocess.Popen(args, env=env)
    try:
        yield child
    finally:
        if child.poll() is None:
            child.terminate()
            try:
                child.wait(timeout=3)
            except subprocess.TimeoutExpired:
                child.kill()
                child.wait()


def drag_source(path):
    gi.require_version("Gtk", "3.0")
    gi.require_version("Gdk", "3.0")
    from gi.repository import Gdk, Gtk

    source = Gtk.EventBox()
    source.add(Gtk.Label(label=path.name))
    source.drag_source_set(Gdk.ModifierType.BUTTON1_MASK, [Gtk.TargetEntry.new("text/uri-list", 0, 0)],
                           Gdk.DragAction.COPY)
    source.connect("drag-data-get", lambda widget, context, selection, info, stamp: selection.set_uris([path.as_uri()]))
    host = Gtk.Window(title="QC file drag")
    host.add(source)
    host.set_default_size(260, 110)
    host.show_all()
    Gtk.main()


class Desktop:
    def __init__(self, evidence):
        self.evidence = evidence
        self.app = wait("Uno X11 window", lambda: window("CaptureRack QC"))
        mouse("windowmove", self.app, 5, 10, "windowsize", self.app, 1024, 965, "windowactivate", "--sync", self.app)

    def resize(self, width, height):
        mouse("windowsize", "--sync", self.app, width, height)
        # X11 acknowledges the resize before Uno arranges the new visual tree.
        wait("arranged studio at " + str(width), lambda: self.bounds("Viewport")[2:] == [width, height])

    def screen(self, name, segmentation="11"):
        picture = self.evidence / (name + ".png")
        command("import", "-window", "root", picture)
        tsv = command("tesseract", picture, "stdout", "--psm", segmentation, "tsv")
        return [word for word in csv.DictReader(io.StringIO(tsv), delimiter="\t") if word.get("text")]

    def word(self, screenshot, text):
        return wait("visible " + text, lambda: next((w for mode in ("11", "6")
                    for w in self.screen(screenshot, mode)
                    if w["text"].strip().strip(":").casefold() == text.casefold()), None))

    def click_word(self, screenshot, text):
        word = self.word(screenshot, text)
        point = (int(word["left"]) + int(word["width"]) // 2, int(word["top"]) + int(word["height"]) // 2)
        mouse("mousemove", *point, "click", 1)
        return point

    def bounds(self, name):
        path = self.evidence / "studio-bounds.json"
        try:
            return wait("arranged " + name, lambda: json.loads(path.read_text()).get(name) if path.exists() else None)
        except RuntimeError:
            app_image(self).save(self.evidence / "missing-control.png")
            raise

    def click_control(self, name, *, y_fraction=.5):
        left, top, right, bottom = self.bounds(name)
        mouse("mousemove", "--window", self.app, (left + right) // 2,
              round(top + (bottom - top) * y_fraction), "click", 1)

    def submit_path(self, path, *, save=False):
        wait("GTK file chooser", lambda: (active := active_window()) and active != self.app)
        mouse("key", "ctrl+a" if save else "ctrl+l")
        time.sleep(0.2)
        mouse("type", "--clearmodifiers", path)
        time.sleep(0.35)
        mouse("key", "Return")
        # GTK may first resolve the typed path before it enables acceptance.
        time.sleep(0.45)
        if (active := active_window()) and active != self.app:
            mouse("key", "Return")
        wait("return from GTK file chooser", lambda: active_window() == self.app)

    def open(self, path, *, browse=False):
        self.click_control("CheckFileButton")
        if not browse:
            self.submit_path(path)
            return
        # Open a GTK bookmark. The mixed-case filename must actually be visible in the list.
        wait("GTK file chooser", lambda: (active := active_window()) and active != self.app)
        self.click_word("picker-bookmark", "Samples")
        try:
            wait("visible GTK file row " + path.name, lambda: visible_control(
                (path.name,), (Atspi.Role.TABLE_CELL, Atspi.Role.TABLE_ROW, Atspi.Role.LIST_ITEM)))
        finally:
            command("import", "-window", "root", self.evidence / "picker-file-list.png")
        # The portal can reorder rows as directory metadata arrives. Accept the exact
        # visible filename so a delayed sort cannot accidentally open cancel.mov.
        self.submit_path(path)

    def choose_output_folder(self):
        wait("GTK output folder chooser", lambda: (active := active_window()) and active != self.app)
        self.click_word("record-folder-chooser", "Recordings")
        try:
            button = wait("GTK directory confirmation", lambda: visible_control(
                ("Submit", "Select", "Open"), (Atspi.Role.PUSH_BUTTON,), enabled=True))
            mouse("mousemove", button.x + button.width // 2, button.y + button.height // 2, "click", 1)
            wait("return from GTK output folder chooser", lambda: active_window() == self.app)
        finally:
            command("import", "-window", "root", self.evidence / "record-folder-selected.png")

    def drop(self, path, target=None, border=None):
        destination = [740, 155]
        if target:
            left, top, right, bottom = self.bounds(target)
            x, y = (left + right) // 2, (top + bottom) // 2
            destination = ["--window", self.app, x, y]

            def highlighted():
                left, top, right, bottom = self.bounds(border)
                strip = app_image(self).crop((left, bottom - 5, right, bottom))
                return sum(n for n, color in strip.getcolors(strip.width * strip.height)
                           if color == (52, 211, 153)) > strip.width // 2
        with process([sys.executable, "-B", __file__, "--drag", str(path)]):
            source = wait("GTK drag source", lambda: window("QC file drag"))
            mouse("windowmove", "--sync", source, 1115, 440 if target else 150)
            time.sleep(0.25)
            mouse("mousemove", "--window", source, 90, 60, "mousedown", 1, "sleep", ".25",
                  "mousemove", "--window", source, 65, 50, "sleep", ".2",
                  "mousemove", 1100, 258, "sleep", ".15", "mousemove", 1014, 241, "sleep", ".2",
                  "mousemove", 890, 200, "sleep", ".2", "mousemove", *destination, "sleep", ".3")
            try:
                if target:
                    mouse("mousemove", "--window", self.app, x + 1, y, "sleep", ".2", "mousemove", *destination)
                    try:
                        wait("RF drag highlight on " + border, highlighted)
                    except RuntimeError:
                        app_image(self).save(self.evidence / (border + "-drop-failure.png"))
                        raise
            finally:
                mouse("mouseup", 1)
            if target:
                wait("RF drag highlight cleared on " + border, lambda: not highlighted())
            time.sleep(0.25)

    def export(self, path, screenshot):
        self.click_control("SaveTsJsonButton")
        self.submit_path(path, save=True)
        wait("saved JSON", lambda: path.is_file() and path.stat().st_size)
        return json.loads(path.read_text(encoding="utf-8-sig"))


def visible_control(names, roles, *, enabled=False):
    context = GLib.MainContext.default()
    while context.pending():
        context.iteration(False)
    nodes = [Atspi.get_desktop(0)]
    while nodes:
        node = nodes.pop()
        if node.get_role() in roles and node.get_name() in names:
            state = node.get_state_set()
            if state.contains(Atspi.StateType.SHOWING) and (not enabled or state.contains(Atspi.StateType.SENSITIVE)):
                rect = node.get_extents(Atspi.CoordType.SCREEN)
                if rect.width > 0 and rect.height > 0:
                    return rect
        for index in range(node.get_child_count()):
            child = node.get_child_at_index(index)
            if child is not None:
                nodes.append(child)
    return None


def app_image(ui):
    # Capture client pixels without window-manager borders. Desktop fixes the X11 client at 1024 x 965.
    data = subprocess.check_output(["import", "-window", ui.app, "-depth", "8", "ppm:-"], timeout=10)
    with Image.open(io.BytesIO(data)) as image:
        return image.convert("RGB")


def frame_number(image, bounds):
    header = image.crop(bounds).convert("L")
    text = io.BytesIO()
    ImageOps.invert(header).resize((header.width * 3, header.height * 3)).save(text, format="PNG")
    result = subprocess.run(["tesseract", "stdin", "stdout", "--psm", "7"], input=text.getvalue(),
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=8, check=True)
    match = re.search(rb"([\d,]+)\s+displayed", result.stdout, re.IGNORECASE)
    if not match:
        match = re.search(rb"\bValid\s+([\d,]+)", result.stdout, re.IGNORECASE)
    return int(match[1].replace(b",", b"")) if match else None


def verify_rf_file(ui):
    ui.resize(1300, 965)
    ui.click_control("QuickSourceButton")
    ui.click_word("rf-source-rack", "Baseband")
    ui.bounds("RfOpenFile")
    # The shared Split default shows instruments only until RF has a decoder.
    ui.click_control("LayoutFocusBtn")
    ui.drop(create_carriers(ui.evidence), "PictureLayers", "Housing")
    ui.word("rf-opened", "Paused")
    ui.click_control("LayoutSpectrumBtn")
    # The hook reports client-pixel coordinates. Capture the same X11 drawable;
    # translating through the reparenting window manager also counts its title bar.
    plot = ui.bounds("InstrumentFft")

    def screenshot(name):
        path = ui.evidence / (name + ".png")
        command("import", "-window", ui.app, path)
        with Image.open(path) as image:
            return image.convert("RGB")

    def carrier(name, expected):
        return require_carrier(lambda: screenshot(name), plot, expected)

    initial = carrier("rf-first-carrier", .25)
    ui.bounds("SecondaryInstrumentSubtitle.RF · ADC")
    ui.click_control("RfOpenFile")
    wait("RF file chooser", lambda: (active := active_window()) and active != ui.app)
    ui.bounds("RfOpenFileLabel.Opening RF file…")
    mouse("key", "Escape")
    wait("RF chooser cancelled", lambda: active_window() == ui.app)
    ui.bounds("RfOpenFileLabel.Open RF file")
    carrier("rf-cancel-retains-carrier", .25)
    ui.click_control("RfAction.Play")
    ui.click_control("RfAction.Pause")
    ui.word("rf-paused", "Paused")
    # Click in the second half of the real slider, then jump to EOF by key.
    slider_left, slider_top, slider_right, slider_bottom = ui.bounds("RfSeek")
    mouse("mousemove", "--window", ui.app, round(slider_left + .66 * (slider_right - slider_left)),
          (slider_top + slider_bottom) // 2, "click", 1)
    moved = carrier("rf-second-carrier", .5)
    # Keep the button down across the midpoint so only the drag can restore the first carrier.
    mouse("mousedown", 1)
    try:
        for fraction in (.60, .45, .30, .20):
            mouse("mousemove", "--window", ui.app, round(slider_left + fraction * (slider_right - slider_left)),
                  (slider_top + slider_bottom) // 2)
    finally:
        mouse("mouseup", 1)
    carrier("rf-dragged-back", .25)
    # Match the measured native slider at the displayed clock, including Page Up.
    clock = "RfPlaybackTime.00:00:{:04.1f} / 00:00:40.0"
    mouse("key", "Home")
    ui.bounds(clock.format(0))
    mouse("key", "Right")
    ui.bounds(clock.format(1))
    mouse("key", "Prior", "Left")
    ui.bounds(clock.format(0))
    mouse("key", "End")
    ui.click_control("RfAction.Replay")
    replay = carrier("rf-replayed", .25)
    ui.click_control("RfPlayPauseButton")
    ui.word("rf-return-paused", "Paused")
    ui.drop(create_iq_steps(ui.evidence), "RfSeek", "RfPlaybackBar")
    ui.word("rf-iq-ready", "Paused")
    ui.bounds("SecondaryInstrumentSubtitle.RF · I/Q")
    ui.click_control("LayoutScopesBtn")
    scope_bounds = ui.bounds("RfScopeViewbox")
    iq_initial = require_iq_window(lambda: screenshot("rf-iq-first"), scope_bounds, stepped=True)
    mouse("mousemove", "--window", ui.app, round(slider_left + .68 * (slider_right - slider_left)),
          (slider_top + slider_bottom) // 2, "click", 1)
    iq_seek = require_iq_window(lambda: screenshot("rf-iq-seek"), scope_bounds, stepped=False)
    # Read back the visible NumberBox text. A correct FFT alone cannot detect
    # a clamped editor or a decimal formatter displaying a 1 Hz rate as zero.
    high_rate = ui.evidence / "rate_125.123456msps.s16"
    high_rate.write_bytes(bytes(8192))
    ui.drop(high_rate, "RfOpenFile", "PlaybackFilePanel")
    ui.word("rf-rate-loaded", "Paused")
    gi.require_version("Gtk", "3.0")
    gi.require_version("Gdk", "3.0")
    from gi.repository import Gdk, Gtk
    clipboard = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)

    def check_editor(expected):
        def matches():
            ui.click_control("FileRate", y_fraction=.78)
            mouse("key", "ctrl+a", "ctrl+c")
            return clipboard.wait_for_text() == expected
        try:
            wait("visible RF rate " + expected, matches)
        except RuntimeError:
            app_image(ui).save(ui.evidence / "rf-rate-failure.png")
            raise

    check_editor("125.123456")
    mouse("type", "0.000001")
    mouse("key", "Return", "Tab")
    check_editor("0.000001")
    app_image(ui).save(ui.evidence / "rf-rate-edited.png")
    ui.click_control("QuickSourceButton")
    ui.click_word("test-source-rack", "Test")
    ui.word("rf-return-test", "Normal")
    (ui.evidence / "rf-playback.json").write_text(json.dumps(
        dict(opened=initial, seek=moved, replay=replay, iq_initial=iq_initial, iq_seek=iq_seek), indent=2))


def preferences_match(path, **expected):
    try:
        saved = json.loads(path.read_text(encoding="utf-8-sig"))
    except FileNotFoundError:
        return False  # Disk persistence runs asynchronously when a flyout closes.
    return all(saved.get(key) == value for key, value in expected.items())


def verify_monitor(ui, app, endpoint):
    prefs = ui.evidence / "preferences.json"

    def shot(name, condition, frame_matches=None):
        def matches():
            image = app_image(ui)
            if not condition(image):
                return None
            number = frame_number(image, ui.bounds("Metrics")) if frame_matches else None
            if frame_matches and (number is None or not frame_matches(number)):
                return None
            image.save(ui.evidence / (name + ".png"))
            return image, number
        try:
            return wait(name, matches, seconds=35)
        except RuntimeError:
            app_image(ui).save(ui.evidence / (name + "-failure.png"))
            raise

    def preview():
        ui.click_control("StartButton")

    def bars(image):
        path = ui.evidence / "studio-bounds.json"
        picture = json.loads(path.read_text()).get("PictureLayers")
        return chart_span(image, (picture[1] + picture[3]) // 2, picture[0], picture[2]) if picture else None

    def meters(image):
        return rail_lengths(image, meter_bounds)

    def children():
        result = subprocess.run(["pgrep", "-P", str(app.pid), "-x", "ffmpeg"], text=True, capture_output=True, check=False)
        return result.stdout.split()

    def release(pids):
        for pid in pids:
            assert not Path("/proc", pid).exists(), f"FFmpeg worker {pid} survived"

    ui.click_control("CaptureModeButton")
    ui.word("monitor-idle", "Idle")
    verify_rf_file(ui)
    ui.resize(450, 965)
    wait("narrow studio toolbar", lambda: ui.bounds("LayoutFocusBtn")[1] == ui.bounds("LayoutScopesBtn")[1])
    # Reach the overflowed last item with keyboard focus in the scrollable native strip.
    ui.click_control("LayoutFocusBtn")
    wait("focus preference", lambda: preferences_match(prefs, WorkspaceLayout="Focus"))
    mouse("key", "Tab", "Tab", "Tab", "Tab", "Return")
    wait("narrow signal events panel", lambda: any(
        word["text"].casefold() == "events" and int(word["top"]) > ui.bounds("LayoutEventsBtn")[3] + 30
        for word in ui.screen("narrow-signal-events")))
    mouse("key", "shift+Tab", "shift+Tab", "shift+Tab", "shift+Tab", "Return")
    ui.resize(1024, 965)
    wait("wide studio header after resize", lambda: ui.bounds("OpenSettingsButton")[0] > 900)
    ui.click_control("QcModeButton")
    ui.bounds("CheckFileButton")
    ui.click_control("OpenSettingsButton")
    ui.bounds("BackButton")
    ui.bounds("OpenSettingsButton")
    mouse("mousemove", "--window", ui.app, 400, 260, "click", 8)
    ui.bounds("CheckFileButton")
    ui.click_control("OpenSettingsButton")
    ui.bounds("BackButton")
    mouse("key", "alt+Left")
    ui.bounds("CheckFileButton")
    ui.click_control("OpenSettingsButton")
    ui.bounds("BackButton")
    mouse("key", "Escape")
    ui.bounds("CheckFileButton")
    # Ctrl+I from QC must return to Capture and open the narrow inspector exactly once.
    mouse("key", "ctrl+i")
    ui.bounds("CloseInspectorButton")
    mouse("key", "Escape")
    wait("Escape dismisses the inspector", lambda: "CloseInspectorButton" not in
         json.loads((ui.evidence / "studio-bounds.json").read_text()))
    ui.bounds("LayoutFocusBtn")
    ui.click_control("OpenSettingsButton")
    ui.click_control("AudioOutputPicker")
    # The private server has A then B. Keyboard selection also works when OCR splits the sink name.
    mouse("key", "End", "Return")
    app_image(ui).save(ui.evidence / "speaker-pinned.png")
    ui.click_control("BackButton")
    wait("pinned speaker device " + endpoint, lambda: preferences_match(prefs, DeviceId=endpoint))
    clips = ui.evidence / "clips"
    ui.click_control("ToggleInspectorButton")
    ui.click_control("BrowseButton")
    ui.choose_output_folder()
    ui.click_control("CloseInspectorButton")
    preview()
    _, frame1 = shot("monitor-focus", bars, lambda n: n >= 0)
    # The lock badge grows on the first frame and moves the adjacent speaker button.
    ui.bounds("StageSignalText.Video locked")
    ui.click_control("AudioMonitorMuteButton")
    wait("speaker listening enabled", lambda: preferences_match(prefs, AudioMonitorEnabled=True))
    playing = check_output(endpoint, (440, 660), (3277, 2333))
    app_image(ui).save(ui.evidence / "speaker-playing.png")
    mouse("key", "Escape")
    ui.click_control("LayoutSpectrumBtn")
    ui.bounds("SecondaryInstrumentTitle.Stereo spectrum")
    ui.bounds("SecondaryInstrumentSubtitle.32-bit · 48 kHz")
    pcm_area = tuple(ui.bounds("SpectrumPlot"))
    pcm_live, _ = shot("pcm-spectrum-playing", lambda im: pcm_tone_peaks(im, pcm_area))
    ui.click_control("LayoutSplitBtn")
    wait("split preference", lambda: preferences_match(prefs, WorkspaceLayout="Split"))
    ui.word("monitor-split-label", "Vectorscope")
    ui.bounds("SecondaryInstrumentSubtitle.Cb horizontal · Cr vertical")
    left, top, right, bottom = ui.bounds("SplitResizeHandle")
    grip_x, grip_y = (left + right) // 2, (top + bottom) // 2
    mouse("mousemove", "--window", ui.app, grip_x, grip_y, "mousedown", 1,
          "mousemove", "--window", ui.app, grip_x, grip_y - 55, "mouseup", 1)
    wait("dragging split divider resizes the actual stage",
         lambda: abs(ui.bounds("SplitResizeHandle")[1] - (top - 55)) < 5)
    left, top, right, bottom = ui.bounds("SplitResizeHandle")
    mouse("mousemove", "--window", ui.app, (left + right) // 2, (top + bottom) // 2,
          "click", "--repeat", 2, "--delay", 90, 1)
    wait("double-click resets split divider", lambda: abs(ui.bounds("SplitResizeHandle")[1] - (grip_y - (bottom-top)//2)) < 5)
    trace_area = tuple(ui.bounds("WaveformPlot"))
    meter_bounds = ui.bounds("MeterRailsHost")
    split, frame2 = shot("monitor-split", lambda im: bars(im) and len(meters(im)) == 2 and
                         trace_pixels(im, trace_area) > 25, lambda n: n > frame1)
    levels = meters(split)
    assert levels[0] > levels[1] > (meter_bounds[3] - meter_bounds[1]) / 4, levels
    left, right = bars(split)
    # Restrict the difference to the chart's six embedded digits, independent of the UI frame counter.
    _, picture_top, _, picture_bottom = ui.bounds("PictureLayers")
    digits = (round(left + .30 * (right-left)), (picture_top + picture_bottom) // 2,
              round(left + .74 * (right-left)), picture_bottom)
    _, newer = shot("monitor-new-picture",
                    lambda im: bars(im) and ImageChops.difference(im.crop(digits), split.crop(digits)).getbbox(),
                    lambda n: n > frame2)
    first_workers = children()
    assert first_workers, "Missing FFmpeg preview worker"

    # In the scopes layout the two plots occupy separate columns and no decoded picture is visible.
    ui.click_control("LayoutScopesBtn")
    # Both layouts have side-by-side instruments. Wait until the picture and divider
    # are gone before using the selectors at their new screen positions.
    def scopes_arranged():
        bounds = json.loads((ui.evidence / "studio-bounds.json").read_text())
        return ("PictureLayers" not in bounds and "SplitResizeHandle" not in bounds
                and "VectorPlot" in bounds and "WaveformPlot" in bounds
                and bounds["WaveformPlot"][2] <= bounds["VectorPlot"][0])
    wait("standalone scope plots", scopes_arranged)
    def select_scopes(key):
        for name in (("ScopeParadeBtn", "ScopeScaleIreBtn") if key == "End" else ("ScopeLumaBtn", "ScopeScaleCodeBtn")):
            ui.click_control(name)

    def scope_text(prefix):
        bounds = json.loads((ui.evidence / "studio-bounds.json").read_bytes())
        return any(name.startswith(prefix) for name in bounds)

    wait("10-bit native code range", lambda: scope_text("LumaScaleDescription.Y′ 0–1023 (10-bit)"))
    wait("measured luma excursions", lambda: scope_text("ScopeStatus.Luma out of range "))
    select_scopes("End")
    wait("window selected RGB parade and IRE", lambda: preferences_match(prefs, ScopeWaveformMode="RgbParade", ScopeLumaScale="Ire"))
    wait("RGB parade IRE caption", lambda: scope_text("LumaScaleDescription.R · G · B · 0–100 IRE"))
    rgb_area = tuple(ui.bounds("WaveformPlot"))
    vector_area = tuple(ui.bounds("VectorPlot"))
    shot("rgb-and-chroma", lambda im: not bars(im) and min(parade_traces(im, rgb_area)) > 10
         and chroma_points(im, vector_area) >= 2, lambda n: n > newer)
    assert children() == first_workers, "Changing instruments reopened the receiver"
    select_scopes("Home")
    ui.click_control("LayoutSplitBtn")

    # Advance via the actual navigation buttons; the moving chart can confuse full-screen OCR.
    ui.click_control("QcModeButton")
    ui.word("monitor-qc-last-dv-report", "79")
    during_qc = check_output(endpoint, (440, 660), (3277, 2333))
    ui.click_control("CaptureModeButton")
    ui.word("monitor-return-layout", "Vectorscope")
    _, returned = shot("monitor-resumed", bars, lambda n: n > newer)
    assert children() == first_workers, "Navigating to QC reopened the receiver"

    def record():
        ui.click_control("RecordButton")

    def writing():
        return any(path.stat().st_size > 4 * 1024 * 1024 for path in clips.glob("*.partial"))

    record()
    wait("first MOV receiving samples", writing)
    ui.click_control("LayoutScopesBtn")
    shot("record-first-scopes", lambda im: not bars(im) and chroma_points(im, vector_area) >= 2)
    record()
    wait("first clip in QC", (ui.evidence / "record-qc-started").is_file)
    first_clip, = clips.glob("*.mov")
    assert not first_clip.with_suffix(".capture.json").exists()
    try:
        record()
        wait("second MOV receiving samples while first QC is held", writing)
        ui.click_control("LayoutSplitBtn")
        _, during = shot("record-second", bars, lambda n: n > returned)
        # Use the two previously observed controls. OCR over the moving chart can take many seconds.
        ui.click_control("AudioMonitorMuteButton")
        app_image(ui).save(ui.evidence / "speaker-muted.png")
        mouse("key", "Escape")
        ui.click_control("LayoutSpectrumBtn")
        pcm_muted, _ = shot("record-muted-spectrum", lambda im: pcm_tone_peaks(im, pcm_area))
        record()
        wait("both MOVs finalized", lambda: len(list(clips.glob("*.mov"))) == 2)
        muted = check_output(endpoint, (0, 0), (0, 0))
        ui.click_control("LayoutSplitBtn")
    finally:
        (ui.evidence / "release-record-qc").touch()
    _, after = shot("record-preview-continues", lambda im: bars(im) and meters(im) == levels and
                    trace_pixels(im, trace_area) > 25, lambda n: n > during)
    ui.click_control("QcModeButton")
    ui.word("record-history", "history")
    wait("both capture reports", lambda: len(list(clips.glob("*.capture.json"))) == 2, seconds=60)
    ui.click_control("QcHistoryList", y_fraction=.25)
    ui.word("record-open-report", "log")
    checks = {}
    for movie in sorted(clips.glob("*.mov")):
        checks[movie.name] = inspect_clip(movie)
        assert checks[movie.name]["no_input"] == checks[movie.name]["missing"] == 0
        report = json.loads(movie.with_suffix(".capture.json").read_text())
        assert report["file"] == str(movie) and report["capture"]["captureError"] is None, report
    assert children() == first_workers, "Recording reopened the preview filter"
    (ui.evidence / "recordings.json").write_text(json.dumps(
        dict(clips=checks, frame_during_second=during, frame_after_stop=after, first_qc_held=True,
             speaker=dict(device=endpoint, playing=playing, while_viewing_qc=during_qc, muted=muted),
             pcm_spectrum=[pcm_tone_peaks(im, pcm_area) for im in (pcm_live, pcm_muted)]), indent=2))
    ui.click_control("CaptureModeButton")
    preview()
    ui.word("monitor-stopped-state", "Idle")
    shot("monitor-stopped", lambda im: not bars(im) and not meters(im))
    release(first_workers)

    ui.click_control("ToggleInspectorButton")
    ui.click_control("ScenarioPicker")
    mouse("key", "Home", "Down", "Return")
    ui.word("monitor-selected-faults", "faults")
    ui.click_control("CloseInspectorButton")
    preview()
    _, first_fault = shot("monitor-restart", bars, lambda n: n < 45)
    # The fault is a twelve-frame blackout. The ballistic meters decay during it and recover on the tone.
    # Legal-range black leaves a flat trace at code 64 on the 0–1023 scale.
    # Check the portion above black for lingering picture detail.
    x0, y0, x1, y1 = trace_area
    above_black = (x0, y0, x1, y0 + round((y1 - y0) * .89))
    def lost_signal(image):
        if bars(image) or trace_pixels(image, above_black) > 5:
            return False
        current = meters(image)
        return len(current) == 2 and all(value < full - 6 for value, full in zip(current, levels))

    loss, lost_index = shot("monitor-loss", lost_signal, lambda n: n >= first_fault)
    relock, restored = shot("monitor-restored", lambda im: bars(im) and meters(im) == levels and
                            trace_pixels(im, trace_area) > 25, lambda n: n > lost_index)
    ui.click_control("LayoutEventsBtn")
    ui.word("signal-gap", "gap")
    ui.word("signal-recovery", "restored")
    def loss_header():
        names = json.loads((ui.evidence / "studio-bounds.json").read_bytes())
        for name in names:
            match = re.fullmatch(r"SecondaryInstrumentSubtitle\.Lock losses: ([0-9]+) · Unlocked ([0-9.]+) s", name)
            if match and int(match[1]) > 0 and float(match[2]) > 0:
                return name
        return None
    wait("event header shows measured loss and duration", loss_header)
    ui.resize(560, 965)
    def narrow_count():
        image = app_image(ui)
        number = frame_number(image, ui.bounds("Metrics"))
        if number is not None and number > restored:
            image.save(ui.evidence / "narrow-live-frame.png")
            return number
        return None
    wait("complete advancing frame number at 560 pixels", narrow_count)
    last_workers = wait("FFmpeg after relock", children)
    mouse("windowactivate", "--sync", ui.app, "key", "alt+F4")
    assert app.wait(timeout=15) == 0
    release(last_workers)
    result = dict(focus=frame1, split=frame2, next_picture=newer, after_qc=returned,
                  pcm_pixels=levels, waveform_pixels=trace_pixels(split, trace_area), restart=first_fault,
                  loss_pcm_pixels=meters(loss), loss_waveform_pixels=trace_pixels(loss, trace_area), lost=lost_index,
                  restored=restored, restored_waveform_pixels=trace_pixels(relock, trace_area), closed_workers=last_workers)
    (ui.evidence / "monitor.json").write_text(json.dumps(result, indent=2))
    print("Linux desktop test-signal monitor:", result, flush=True)


def verify(executable, fixtures, evidence):
    evidence.mkdir(parents=True, exist_ok=False)
    media = evidence / "fixtures"
    media.mkdir()
    clips = evidence / "clips"
    clips.mkdir()
    for filename in ("continuity.ts", "truncated.dv"):
        shutil.copyfile(fixtures / filename, media / filename)
    clean = media / "clean.MoV"
    shutil.copyfile(fixtures / "clean.mov", clean)
    shutil.copyfile(clean, media / "cancel.mov")
    # Completed checks use the installed FFmpeg tools. Cancellation and overlapping clips use explicit probe gates.
    tool = shutil.which("ffprobe")
    if not tool:
        raise RuntimeError("Missing ffprobe")
    wrapper = evidence / "ffprobe"
    started = evidence / "probe-started"
    # Hold the first recorded clip inside real QC until the second is written, then forward to the real probe.
    wrapper.write_text("#!/bin/sh\ncase \"$*\" in *'/cancel.mov'*) touch " + shlex.quote(str(started)) +
                       " && exec sleep 45;;\n*" + shlex.quote(str(clips) + "/") + "*) touch " +
                       shlex.quote(str(evidence / "record-qc-started")) + "\nwhile [ ! -e " +
                       shlex.quote(str(evidence / "release-record-qc")) + ' ]; do sleep .1; done;;\nesac\nexec ' +
                       shlex.quote(tool) + ' "$@"\n', encoding="utf-8")
    wrapper.chmod(0o755)
    config = evidence / "desktop-config"
    (config / "gtk-3.0").mkdir(parents=True)
    (config / "gtk-3.0/bookmarks").write_text(media.as_uri() + " Samples\n" + clips.as_uri() + " Recordings\n", encoding="utf-8")
    (config / "xdg-desktop-portal").mkdir()
    (config / "xdg-desktop-portal/portals.conf").write_text("[preferred]\ndefault=gtk\n", encoding="utf-8")
    hook = evidence / "window-hook"
    subprocess.run(["dotnet", "build", str(Path(__file__).with_name("uno_recording_window") / "WindowCheck.csproj"),
                    "-c", "Release", "-o", str(hook), "-p:UnoRuntimeDirectory=" + str(executable.parent)], check=True)
    preferences = evidence / "preferences.json"
    preferences.write_text(json.dumps({"Theme": "Dark", "LanguageOverride": "en"}))
    env = dict(os.environ, CAPTURERACK_UNO_PREFERENCES=str(preferences), DOTNET_STARTUP_HOOKS=str(hook / "WindowCheck.dll"),
               CAPTURERACK_WINDOW_CHECK=str(evidence), CAPTURERACK_STUDIO_BOUNDS=str(evidence / "studio-bounds.json"), PATH=str(evidence) + ":" + os.environ["PATH"], XDG_CONFIG_HOME=str(config),
               XDG_DATA_HOME=str(evidence / "desktop-data"))
    with ExitStack() as stack:
        stack.enter_context(process(["openbox"]))
        wait("window manager", lambda: "_NET_SUPPORTING_WM_CHECK(WINDOW)" in command("xprop", "-root", "_NET_SUPPORTING_WM_CHECK"))
        command("dbus-update-activation-environment", "DISPLAY", "XAUTHORITY", "XDG_CURRENT_DESKTOP", "GDK_BACKEND",
                "XDG_CONFIG_HOME=" + env["XDG_CONFIG_HOME"], "XDG_DATA_HOME=" + env["XDG_DATA_HOME"])
        _, endpoint = stack.enter_context(test_outputs())
        env["PULSE_SERVER"] = os.environ["PULSE_SERVER"]
        application = stack.enter_context(process([str(executable)], env=env))
        ui = Desktop(evidence)
        ui.resize(1300, 965)
        ui.click_control("QuickSourceButton")
        ui.click_word("decklink-source", "Blackmagic")
        ui.word("decklink-runtime-missing", "repair")
        ui.click_word("decklink-inspector", "Refresh")
        ui.word("decklink-refreshed", "repair")
        ui.click_control("QcModeButton")
        ui.bounds("CheckFileButton")
        ui.bounds("CaptureFooter")
        ui.click_control("CaptureModeButton")
        ui.word("decklink-restored", "repair")
        ui.click_word("decklink-return", "Return")
        ui.resize(1024, 965)
        ui.click_control("QcModeButton")
        ui.bounds("CheckFileButton")
        ui.open(clean, browse=True)
        ui.click_control("QcToggleInlineLogButton")
        ui.bounds("QcInlineLogText")
        log = json.loads((media / "clean.capture.json").read_text(encoding="utf-8-sig"))["qc"]
        assert log["status"] == "Passed", log
        assert (log["decoded"]["videoFrames"], log["decoded"]["audioSampleFrames"]) == (3, 5760), log
        assert (media / "clean.framemd5").stat().st_size and (media / (clean.name + ".qctools.xml.gz")).stat().st_size

        ui.open(media / "cancel.mov")
        wait("running ffprobe on cancellation input", started.is_file)
        ui.click_control("QcCancelButton")
        ui.word("cancelled", "cancelled")
        cancelled = json.loads((media / "cancel.capture.json").read_text(encoding="utf-8-sig"))["qc"]
        assert cancelled["status"] == "Cancelled" and cancelled["decoded"] is None, cancelled
        assert not (media / "cancel.framemd5").exists() and not (media / "cancel.mov.qctools.xml.gz").exists()

        ui.drop(media / "continuity.ts")
        ui.word("ts", "warnings")
        ts = ui.export(evidence / "transport.json", "ts-report")
        assert ts["success"] and (ts["analysis"]["packets"], ts["analysis"]["continuity_errors"],
                                  ts["analysis"]["first_continuity_error_packet"]) == (128, 1, 70), ts

        ui.drop(media / "truncated.dv")
        ui.word("dv", "79")
        dv = ui.export(evidence / "dv.json", "dv-report")
        assert not dv["success"] and (dv["analysis"]["frames"], dv["analysis"]["trailing_bytes"]) == (1, 79), dv
        verify_monitor(ui, application, endpoint)
        (evidence / "studio-bounds.json").unlink(missing_ok=True)
        reopened = stack.enter_context(process([str(executable)], env=env))
        restored = Desktop(evidence)
        restored.click_control("CaptureModeButton")
        restored.word("speaker-restart-tab", "Idle")
        restored.click_control("StartButton")
        wait("first frame after relaunch", lambda: frame_number(app_image(restored), restored.bounds("Metrics")) is not None)
        muted = check_output(endpoint, (0, 0), (0, 0))
        # The earlier run exercises the toolbar button. After restoring TimingFaults,
        # the lock badge can move that button between an X11 bounds snapshot and a click.
        mouse("key", "m")
        wait("restored speaker unmuted on the selected endpoint", lambda:
             preferences_match(preferences, AudioMonitorEnabled=True, DeviceId=endpoint))
        playing = check_output(endpoint, (440, 660), (3277, 2333))
        (evidence / "speaker-restored.json").write_text(json.dumps(
            dict(device=endpoint, muted=muted, unmuted=playing), indent=2))
        mouse("key", "Escape", "alt+F4")
        assert reopened.wait(timeout=15) == 0
    print("Linux desktop QC passed: open, view log, cancel, file drops, both exported reports.", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--drag", type=Path)
    parser.add_argument("--app", type=Path)
    parser.add_argument("--fixtures", type=Path)
    parser.add_argument("--evidence", type=Path)
    options = parser.parse_args()
    if options.drag:
        drag_source(options.drag)
    elif options.app and options.fixtures and options.evidence:
        verify(options.app.resolve(), options.fixtures.resolve(), options.evidence.resolve())
    else:
        parser.error("--app, --fixtures and --evidence are required")
