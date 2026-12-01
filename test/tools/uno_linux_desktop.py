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
from uno_monitor_pixels import chart_span, chroma_points, meter_lengths, parade_traces, pcm_tone_peaks, trace_pixels
from verify_test_signal_movies import inspect_clip
from uno_rf_playback import create_carriers, create_iq_steps, require_carrier, require_iq_window
from speaker.verify_loopback import check_output, test_outputs

import gi
gi.require_version("Atspi", "2.0")
from gi.repository import Atspi, GLib


def command(*args):
    return subprocess.check_output(list(map(str, args)), text=True, timeout=10).strip()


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

    def screen(self, name):
        picture = self.evidence / (name + ".png")
        command("import", "-window", "root", picture)
        tsv = command("tesseract", picture, "stdout", "--psm", "11", "tsv")
        return [word for word in csv.DictReader(io.StringIO(tsv), delimiter="\t") if word.get("text")]

    def word(self, screenshot, text):
        return wait("visible " + text, lambda: next((w for w in self.screen(screenshot)
                    if w["text"].strip().strip(":").casefold() == text.casefold()), None))

    def click_word(self, screenshot, text):
        word = self.word(screenshot, text)
        point = (int(word["left"]) + int(word["width"]) // 2, int(word["top"]) + int(word["height"]) // 2)
        mouse("mousemove", *point, "click", 1)
        return point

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
        mouse("mousemove", "--window", self.app, 909, 31, "click", 1)
        if not browse:
            self.submit_path(path)
            return
        # Open a GTK bookmark. The mixed-case filename must actually be visible in the list.
        wait("GTK file chooser", lambda: (active := active_window()) and active != self.app)
        self.click_word("picker-bookmark", "Samples")
        try:
            row = wait("visible GTK file row " + path.name, lambda: visible_control(
                (path.name,), (Atspi.Role.TABLE_CELL, Atspi.Role.TABLE_ROW, Atspi.Role.LIST_ITEM)))
        finally:
            command("import", "-window", "root", self.evidence / "picker-file-list.png")
        mouse("mousemove", row.x + row.width // 2, row.y + row.height // 2, "click", "--repeat", 2, 1)
        wait("return from GTK file chooser", lambda: active_window() == self.app)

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

    def drop(self, path):
        with process([sys.executable, "-B", __file__, "--drag", str(path)]):
            source = wait("GTK drag source", lambda: window("QC file drag"))
            mouse("windowmove", "--sync", source, 1115, 150)
            time.sleep(0.25)
            mouse("mousemove", "--window", source, 90, 60, "mousedown", 1, "sleep", ".25",
                  "mousemove", "--window", source, 65, 50, "sleep", ".2",
                  "mousemove", 1100, 258, "sleep", ".15", "mousemove", 1014, 241, "sleep", ".2",
                  "mousemove", 890, 200, "sleep", ".2", "mousemove", 740, 155, "sleep", ".3", "mouseup", 1)
            time.sleep(0.25)

    def export(self, path, screenshot):
        self.click_word(screenshot, "Save")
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


def frame_number(image, *, wrapped=False):
    top, bottom = (160, 300) if wrapped else (138, 183)
    header = image.crop((image.width - 170, top, image.width - 12, bottom)).convert("L")
    text = io.BytesIO()
    ImageOps.invert(header).resize((header.width * 3, header.height * 3)).save(text, format="PNG")
    result = subprocess.run(["tesseract", "stdin", "stdout", "--psm", "11" if wrapped else "7"], input=text.getvalue(),
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=8, check=True)
    # The status immediately to the left may itself end in "input frame 9...".
    # The live counter occupies the rightmost end of its rendered line.
    match = re.search(rb"\bFrame\s*([0-9]+)[ \t]*$", result.stdout, re.IGNORECASE | re.MULTILINE)
    return int(match[1]) if match else None


def verify_rf_file(ui):
    # The source selector is on the right of the monitor header (the test
    # scenario below it also has a "Test signal" label).
    mouse("mousemove", "--window", ui.app, 905, 30, "click", 1, "key", "Home", "Down", "Return")
    ui.click_word("rf-open", "Open")
    ui.submit_path(create_carriers(ui.evidence))
    ui.word("rf-opened", "Paused")
    heading = ui.word("rf-plot", "spectrum")
    reading = ui.word("rf-reading", "min")
    top = int(heading["top"]) + int(heading["height"]) + 2
    bottom = int(reading["top"]) - 2
    geometry = dict(line.split("=", 1) for line in mouse("getwindowgeometry", "--shell", ui.app).splitlines())
    plot = (int(heading["left"]) - 12, top, int(geometry["X"]) + int(geometry["WIDTH"]) - 12, bottom)

    def screenshot(name):
        path = ui.evidence / (name + ".png")
        command("import", "-window", "root", path)
        with Image.open(path) as image:
            return image.convert("RGB")

    def carrier(name, expected):
        return require_carrier(lambda: screenshot(name), plot, expected)

    initial = carrier("rf-first-carrier", .25)
    play = ui.click_word("rf-play", "Play")
    ui.click_word("rf-pause", "Pause")
    ui.word("rf-paused", "Paused")
    # Click in the second half of the real slider, then jump to EOF by key.
    mouse("mousemove", 662, play[1], "click", 1)
    moved = carrier("rf-second-carrier", .5)
    mouse("key", "End")
    ui.click_word("rf-end", "Replay")
    replay = carrier("rf-replayed", .25)
    ui.click_word("rf-stop", "Pause")
    ui.word("rf-return-paused", "Paused")
    ui.click_word("rf-open-iq", "Open")
    ui.submit_path(create_iq_steps(ui.evidence))
    ui.word("rf-iq-ready", "Paused")
    _, selector_y = ui.click_word("rf-instrument", "spectrum")
    mouse("key", "Home", "Down", "Return")
    left, width = int(geometry["X"]), int(geometry["WIDTH"])
    scope_bounds = (round(left + width * .23), selector_y + 24,
                    left + width - 24, int(reading["top"]) - 12)
    iq_initial = require_iq_window(lambda: screenshot("rf-iq-first"), scope_bounds, stepped=True)
    mouse("mousemove", round(left + width * .68), play[1], "click", 1)
    iq_seek = require_iq_window(lambda: screenshot("rf-iq-seek"), scope_bounds, stepped=False)
    # Read back the visible NumberBox text. A correct FFT alone cannot detect
    # a clamped editor or a decimal formatter displaying a 1 Hz rate as zero.
    high_rate = ui.evidence / "rate_125.123456msps.s16"
    high_rate.write_bytes(bytes(8192))
    ui.click_word("rf-open-rate", "Open")
    ui.submit_path(high_rate)
    ui.word("rf-rate-loaded", "Paused")
    gi.require_version("Gtk", "3.0")
    gi.require_version("Gdk", "3.0")
    from gi.repository import Gdk, Gtk
    clipboard = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)

    def check_editor(expected):
        def matches():
            mouse("mousemove", "--window", ui.app, 72, 154, "click", 1, "key", "ctrl+a", "ctrl+c")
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
    mouse("mousemove", "--window", ui.app, 905, 30, "click", 1, "key", "Home", "Return")
    ui.word("rf-return-test", "Normal")
    (ui.evidence / "rf-playback.json").write_text(json.dumps(
        dict(opened=initial, seek=moved, replay=replay, iq_initial=iq_initial, iq_seek=iq_seek), indent=2))


def verify_monitor(ui, app, endpoint):
    prefs = ui.evidence / "desktop-data" / "CaptureRack" / "Uno" / "preferences.json"

    def preferences_match(**expected):
        try:
            saved = json.loads(prefs.read_text(encoding="utf-8-sig"))
        except FileNotFoundError:
            return False  # Disk persistence runs asynchronously when a flyout closes.
        return all(saved.get(key) == value for key, value in expected.items())

    def shot(name, condition, frame_matches=None):
        def matches():
            image = app_image(ui)
            if not condition(image):
                return None
            number = frame_number(image) if frame_matches else None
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
        # The accent button is hard for OCR to recognize. Its right edge tracks the fixed client size.
        mouse("mousemove", "--window", ui.app, 948, 116, "click", 1)

    def bars(image):
        return chart_span(image, image.height // 2, 16, image.width - 16)

    def meters(image):
        return meter_lengths(image, 50, image.width - 16, image.height - 65)

    def children():
        result = subprocess.run(["pgrep", "-P", str(app.pid), "-x", "ffmpeg"], text=True, capture_output=True, check=False)
        return result.stdout.split()

    def release(pids):
        for pid in pids:
            assert not Path("/proc", pid).exists(), f"FFmpeg worker {pid} survived"

    ui.click_word("monitor-tab", "Monitor")
    ui.word("monitor-idle", "Stopped")
    verify_rf_file(ui)
    mouse("windowsize", "--sync", ui.app, 450, 965)
    events = ui.word("narrow-events-button", "Events")
    focus = ui.word("narrow-focus-button", "Focus")
    assert int(events["top"]) > int(focus["top"]) + int(focus["height"]), (focus, events)
    ui.click_word("narrow-select-events", "Events")
    wait("narrow signal events panel", lambda: any(
        word["text"].casefold() == "events" and int(word["top"]) > int(events["top"]) + 30
        for word in ui.screen("narrow-signal-events")))
    ui.click_word("narrow-restore-focus", "Focus")
    mouse("windowsize", "--sync", ui.app, 1024, 965)
    ui.click_word("speaker-settings", "Settings")
    ui.click_word("speaker-devices", "default")
    # The private server has A then B. Keyboard selection also works when OCR splits the sink name.
    mouse("key", "End", "Return")
    app_image(ui).save(ui.evidence / "speaker-pinned.png")
    mouse("key", "Escape")
    wait("pinned speaker device " + endpoint, lambda: preferences_match(DeviceId=endpoint))
    clips = ui.evidence / "clips"
    mouse("mousemove", "--window", ui.app, 694, 116, "click", 1)
    ui.choose_output_folder()
    preview()
    _, frame1 = shot("monitor-focus", bars, lambda n: n >= 0)
    speaker_button = ui.click_word("speaker-controls", "Speakers")
    mute_button = ui.click_word("speaker-unmute", "Mute")
    playing = check_output(endpoint, (440, 660), (3277, 2333))
    app_image(ui).save(ui.evidence / "speaker-playing.png")
    mouse("key", "Escape")
    pcm_button = ui.click_word("pcm-spectrum-view", "Spectrum")
    pcm_area = (16, 237, 1008, 858)
    pcm_live, _ = shot("pcm-spectrum-playing", lambda im: pcm_tone_peaks(im, pcm_area))
    split_button = ui.click_word("monitor-to-split", "split")
    ui.word("monitor-split-label", "Vectorscope")
    trace_area = (693, 245, 994, 474)  # Top of the Y plot. Exclude legal black and the separate vector plot.
    split, frame2 = shot("monitor-split", lambda im: bars(im) and len(meters(im)) == 2 and
                         trace_pixels(im, trace_area) > 25, lambda n: n > frame1)
    levels = meters(split)
    assert levels[0] > levels[1] > split.width / 4, levels
    left, right = bars(split)
    # Restrict the difference to the chart's six embedded digits, independent of the UI frame counter.
    digits = (round(left + .30 * (right-left)), 614, round(left + .74 * (right-left)), 709)
    _, newer = shot("monitor-new-picture",
                    lambda im: bars(im) and ImageChops.difference(im.crop(digits), split.crop(digits)).getbbox(),
                    lambda n: n > frame2)
    first_workers = children()
    assert first_workers, "Missing FFmpeg preview worker"

    # In the scopes layout the two plots occupy separate columns and no decoded picture is visible.
    scopes_button = ui.click_word("standalone-scopes", "Scopes")
    # The fixed-size client positions both selectors above the charts. The
    # graph lines otherwise affect full-screen OCR of the selected labels.
    def select_scopes(key):
        for x in (92, 219):
            mouse("mousemove", "--window", ui.app, x, 211, "click", 1, "key", key, "Return")

    select_scopes("End")
    wait("window selected RGB parade and IRE", lambda: preferences_match(ScopeWaveformMode="RgbParade", ScopeLumaScale="Ire"))
    rgb_area = (20, 247, 505, 850)
    vector_area = (524, 247, 997, 850)
    shot("rgb-and-chroma", lambda im: not bars(im) and min(parade_traces(im, rgb_area)) > 10
         and chroma_points(im, vector_area) >= 2, lambda n: n > newer)
    assert children() == first_workers, "Changing instruments reopened the receiver"
    select_scopes("Home")
    mouse("mousemove", *split_button, "click", 1)

    # Advance via the actual navigation buttons; the moving chart can confuse full-screen OCR.
    mouse("mousemove", "--window", ui.app, 352, 30, "click", 1)
    ui.word("monitor-qc-last-dv-report", "79")
    during_qc = check_output(endpoint, (440, 660), (3277, 2333))
    mouse("mousemove", "--window", ui.app, 301, 30, "click", 1)
    ui.word("monitor-return-layout", "Vectorscope")
    _, returned = shot("monitor-resumed", bars, lambda n: n > newer)
    assert children() == first_workers, "Navigating to QC reopened the receiver"

    def record():
        mouse("mousemove", "--window", ui.app, 809, 116, "click", 1)

    def writing():
        return any(path.stat().st_size > 4 * 1024 * 1024 for path in clips.glob("*.partial"))

    record()
    wait("first MOV receiving samples", writing)
    mouse("mousemove", *scopes_button, "click", 1)
    shot("record-first-scopes", lambda im: not bars(im) and chroma_points(im, vector_area) >= 2)
    record()
    wait("first clip in QC", (ui.evidence / "record-qc-started").is_file)
    first_clip, = clips.glob("*.mov")
    assert not first_clip.with_suffix(".capture.json").exists()
    try:
        record()
        wait("second MOV receiving samples while first QC is held", writing)
        mouse("mousemove", *split_button, "click", 1)
        _, during = shot("record-second", bars, lambda n: n > returned)
        # Use the two previously observed controls. OCR over the moving chart can take many seconds.
        mouse("mousemove", *speaker_button, "click", 1, "sleep", ".3", "mousemove", *mute_button, "click", 1)
        app_image(ui).save(ui.evidence / "speaker-muted.png")
        mouse("key", "Escape")
        mouse("mousemove", *pcm_button, "click", 1)
        pcm_muted, _ = shot("record-muted-spectrum", lambda im: pcm_tone_peaks(im, pcm_area))
        record()
        wait("both MOVs finalized", lambda: len(list(clips.glob("*.mov"))) == 2)
        muted = check_output(endpoint, (0, 0), (0, 0))
        mouse("mousemove", *split_button, "click", 1)
    finally:
        (ui.evidence / "release-record-qc").touch()
    _, after = shot("record-preview-continues", lambda im: bars(im) and meters(im) == levels and
                    trace_pixels(im, trace_area) > 25, lambda n: n > during)
    mouse("mousemove", "--window", ui.app, 352, 30, "click", 1)
    ui.word("record-history", "clips")
    wait("both capture reports", lambda: len(list(clips.glob("*.capture.json"))) == 2, seconds=60)
    ui.click_word("record-reports", "View")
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
    mouse("mousemove", "--window", ui.app, 301, 30, "click", 1)
    preview()
    ui.word("monitor-stopped-state", "Stopped")
    shot("monitor-stopped", lambda im: not bars(im) and not meters(im))
    release(first_workers)

    ui.click_word("monitor-scenario", "Normal")
    ui.click_word("monitor-choose-faults", "faults")
    preview()
    _, first_fault = shot("monitor-restart", bars, lambda n: n < 45)
    # The fault is a twelve-frame blackout. The ballistic meters decay during it and recover on the tone.
    def lost_signal(image):
        if max(image.getpixel((310, 480))) > 8 or bars(image) or trace_pixels(image, trace_area) > 5:
            return False
        current = meters(image)
        return len(current) == 2 and all(value < full - 6 for value, full in zip(current, levels))

    loss, lost_index = shot("monitor-loss", lost_signal, lambda n: 45 <= n % 120 <= 56)
    relock, restored = shot("monitor-restored", lambda im: bars(im) and meters(im) == levels and
                            trace_pixels(im, trace_area) > 25, lambda n: n > lost_index)
    ui.click_word("signal-events", "Events")
    ui.word("signal-gap", "gap")
    ui.word("signal-recovery", "restored")
    mouse("windowsize", "--sync", ui.app, 560, 965)
    def narrow_count():
        image = app_image(ui)
        number = frame_number(image, wrapped=True)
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
    env = dict(os.environ, PATH=str(evidence) + ":" + os.environ["PATH"], XDG_CONFIG_HOME=str(config),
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
        ui.word("ready", "Ready")
        ui.open(clean, browse=True)
        ui.click_word("mov", "View")
        ui.word("mov-log", "Hide")
        log = json.loads((media / "clean.capture.json").read_text(encoding="utf-8-sig"))["qc"]
        assert log["status"] == "Passed", log
        assert (log["decoded"]["videoFrames"], log["decoded"]["audioSampleFrames"]) == (3, 5760), log
        assert (media / "clean.framemd5").stat().st_size and (media / (clean.name + ".qctools.xml.gz")).stat().st_size

        ui.open(media / "cancel.mov")
        wait("running ffprobe on cancellation input", started.is_file)
        # The open/cancel group has a fixed right edge at the chosen client size.
        mouse("mousemove", "--window", ui.app, 923, 31, "click", 1)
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
        reopened = stack.enter_context(process([str(executable)], env=env))
        restored = Desktop(evidence)
        # The WM can finish moving the relaunched window after the first OCR
        # snapshot. Confirm the monitor tab is open before using client coordinates.
        def monitor_ready():
            words = restored.screen("speaker-restart-tab")
            if any(word["text"].casefold() == "stopped" for word in words):
                return True
            tab = next((word for word in words if word["text"].casefold() == "monitor"), None)
            if tab:
                mouse("mousemove", int(tab["left"]) + int(tab["width"]) // 2,
                      int(tab["top"]) + int(tab["height"]) // 2, "click", 1)
            return False

        wait("restored monitor workspace", monitor_ready)
        mouse("mousemove", "--window", restored.app, 948, 116, "click", 1)
        wait("first frame after relaunch", lambda: frame_number(app_image(restored)) is not None)
        muted = check_output(endpoint, (0, 0), (0, 0))
        restored.click_word("speaker-restart-controls", "Speakers")
        restored.click_word("speaker-restart-unmute", "Mute")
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
