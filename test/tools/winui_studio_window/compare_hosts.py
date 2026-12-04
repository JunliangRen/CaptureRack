"""Exercise shared settings in the native and Uno Windows windows and compare arranged controls."""
import json
import os
from pathlib import Path
import subprocess
import sys


def compare(native, uno):
    assert native["backVisible"] and uno["backVisible"]
    assert native["focused"] == uno["focused"] == "BackButton"
    assert native["scale"] == uno["scale"], (native["scale"], uno["scale"])
    assert native["noticeTitle"] == uno["noticeTitle"], (native["noticeTitle"], uno["noticeTitle"])
    for dimension in ["ActualWidth", "ActualHeight"]:
        assert abs(native[dimension] - uno[dimension]) <= 1, (dimension, native, uno)
    assert [r["name"] for r in native["rows"]] == [r["name"] for r in uno["rows"]]
    for state in native, uno:
        assert state["scale"] > 0
        assert all(r["width"] >= 165 and r["height"] >= 24 for r in state["rows"]), state
        assert all(a["Y"] + a["height"] <= b["Y"] for a, b in zip(state["rows"], state["rows"][1:])), state
    for left, right in zip(native["rows"], uno["rows"]):
        assert left["tags"] == right["tags"], (left, right)
        assert left["automationName"] and left["automationName"] == right["automationName"], (left, right)
        assert left["IsTabStop"] and right["IsTabStop"], (left, right)
        # The device picker may grow to the system endpoint name. Compare the common trailing edge.
        assert abs((left["X"] + left["width"]) - (right["X"] + right["width"])) <= 3, (left, right)
        # WinUI and Skia use different font line metrics. A full line of drift is a regression.
        assert abs(left["Y"] - right["Y"]) <= 10, (left, right)
        assert abs(left["height"] - right["height"]) < 3, (left, right)
        if left["name"] in ("ThemePicker", "LanguagePicker"):
            assert abs(left["width"] - right["width"]) < 3, (left, right)
        elif left["tags"]:
            # The deinterlacing menu sizes to a long label with different native/Skia font metrics.
            assert abs(left["width"] - right["width"]) <= 10, (left, right)


if __name__ == "__main__":
    from verify import exercise

    checkout, app, evidence = (Path(arg).resolve() for arg in sys.argv[1:])
    evidence.mkdir(parents=True, exist_ok=False)
    os.environ["CAPTURERACK_SETTINGS_CHECK"] = "1"
    # The hosted Windows desktop can be smaller than the development display.
    import ctypes
    user32 = ctypes.windll.user32
    scale = max(1, user32.GetDpiForSystem() / 96)
    for key, axis, margin, limit in (("WIDTH", 0, 64, 900), ("HEIGHT", 1, 120, 600)):
        os.environ["CAPTURERACK_STUDIO_" + key] = str(min(limit, int(user32.GetSystemMetrics(axis) / scale) - margin))
    exercise(checkout, evidence / "native", True)
    subprocess.run([sys.executable, Path(__file__).resolve().parents[1] / "uno_recording_window/verify.py",
                    app, evidence / "uno"], check=True)
    compare(*(json.loads((evidence / host / "settings-matched.json").read_bytes()) for host in ("native", "uno")))
    print("Both Windows hosts passed the settings and QC window comparison.")
