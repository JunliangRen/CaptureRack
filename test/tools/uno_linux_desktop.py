"""Drive the published Uno app with X11 pointer/keyboard input in an isolated Xvfb/DBus session."""

import argparse
import csv
import io
import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import time
from contextlib import ExitStack, contextmanager

import gi
gi.require_version("Atspi", "2.0")
from gi.repository import Atspi, GLib


def command(*args):
    return subprocess.check_output(list(map(str, args)), text=True, timeout=10).strip()


def mouse(*args):
    return command("xdotool", *args)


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
        mouse("mousemove", int(word["left"]) + int(word["width"]) // 2,
              int(word["top"]) + int(word["height"]) // 2, "click", 1)

    def submit_path(self, path, *, save=False):
        wait("GTK file chooser", lambda: mouse("getactivewindow") != self.app)
        mouse("key", "ctrl+a" if save else "ctrl+l")
        time.sleep(0.2)
        mouse("type", "--clearmodifiers", path)
        time.sleep(0.35)
        mouse("key", "Return")
        # GTK may first resolve the typed path before it enables acceptance.
        time.sleep(0.45)
        if mouse("getactivewindow") != self.app:
            mouse("key", "Return")
        wait("return from GTK file chooser", lambda: mouse("getactivewindow") == self.app)

    def open(self, path, *, browse=False):
        mouse("mousemove", "--window", self.app, 909, 31, "click", 1)
        if not browse:
            self.submit_path(path)
            return
        # Open a GTK bookmark. The mixed-case filename must actually be visible in the list.
        wait("GTK file chooser", lambda: mouse("getactivewindow") != self.app)
        self.click_word("picker-bookmark", "Samples")
        try:
            row = wait("visible GTK file row " + path.name, lambda: visible_file_row(path.name))
        finally:
            command("import", "-window", "root", self.evidence / "picker-file-list.png")
        mouse("mousemove", row.x + row.width // 2, row.y + row.height // 2, "click", "--repeat", 2, 1)
        wait("return from GTK file chooser", lambda: mouse("getactivewindow") == self.app)

    def drop(self, path):
        with process([sys.executable, __file__, "--drag", str(path)]):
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


def visible_file_row(name):
    context = GLib.MainContext.default()
    while context.pending():
        context.iteration(False)
    nodes = [Atspi.get_desktop(0)]
    while nodes:
        node = nodes.pop()
        if node.get_role() in (Atspi.Role.TABLE_CELL, Atspi.Role.TABLE_ROW, Atspi.Role.LIST_ITEM):
            if node.get_name() == name and node.get_state_set().contains(Atspi.StateType.SHOWING):
                rect = node.get_extents(Atspi.CoordType.SCREEN)
                if rect.width > 0 and rect.height > 0:
                    return rect
        for index in range(node.get_child_count()):
            child = node.get_child_at_index(index)
            if child is not None:
                nodes.append(child)
    return None


def verify(executable, fixtures, evidence):
    evidence.mkdir(parents=True, exist_ok=False)
    media = evidence / "fixtures"
    media.mkdir()
    for filename in ("continuity.ts", "truncated.dv"):
        shutil.copyfile(fixtures / filename, media / filename)
    clean = media / "clean.MoV"
    shutil.copyfile(fixtures / "clean.mov", clean)
    shutil.copyfile(clean, media / "cancel.mov")
    # Delay only the cancellation input. All completed QC operations use real FFmpeg.
    tool = shutil.which("ffprobe")
    if not tool:
        raise RuntimeError("Missing ffprobe")
    wrapper = evidence / "ffprobe"
    started = evidence / "probe-started"
    wrapper.write_text("#!/bin/sh\ncase \"$*\" in *'/cancel.mov'*) touch " + shlex.quote(str(started)) +
                       " && exec sleep 45;; esac\nexec " + shlex.quote(tool) + ' "$@"\n', encoding="utf-8")
    wrapper.chmod(0o755)
    config = evidence / "desktop-config"
    (config / "gtk-3.0").mkdir(parents=True)
    (config / "gtk-3.0/bookmarks").write_text(media.as_uri() + " Samples\n", encoding="utf-8")
    (config / "xdg-desktop-portal").mkdir()
    (config / "xdg-desktop-portal/portals.conf").write_text("[preferred]\ndefault=gtk\n", encoding="utf-8")
    env = dict(os.environ, PATH=str(evidence) + ":" + os.environ["PATH"], XDG_CONFIG_HOME=str(config),
               XDG_DATA_HOME=str(evidence / "desktop-data"))
    with ExitStack() as stack:
        stack.enter_context(process(["openbox"]))
        wait("window manager", lambda: "_NET_SUPPORTING_WM_CHECK(WINDOW)" in command("xprop", "-root", "_NET_SUPPORTING_WM_CHECK"))
        command("dbus-update-activation-environment", "DISPLAY", "XAUTHORITY", "XDG_CURRENT_DESKTOP", "GDK_BACKEND",
                "XDG_CONFIG_HOME=" + env["XDG_CONFIG_HOME"], "XDG_DATA_HOME=" + env["XDG_DATA_HOME"])
        stack.enter_context(process([str(executable)], env=env))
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
