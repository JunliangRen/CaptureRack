"""Exercise shared settings in the native and Uno Windows windows and compare arranged controls."""
import json
import os
from pathlib import Path
import subprocess
import sys

from verify import exercise


def compare(native, uno):
    assert native["backVisible"] and uno["backVisible"]
    assert native["focused"] == uno["focused"] == "BackButton"
    for dimension in ["ActualWidth", "ActualHeight", "scale"]:
        assert abs(native[dimension] - uno[dimension]) <= 1, (dimension, native, uno)
    assert [r["name"] for r in native["rows"]] == [r["name"] for r in uno["rows"]]
    for state in native, uno:
        assert state["scale"] > 0
        assert all(r["width"] >= 165 and r["height"] >= 24 for r in state["rows"]), state
        assert all(a["Y"] + a["height"] <= b["Y"] for a, b in zip(state["rows"], state["rows"][1:])), state
    for left, right in zip(native["rows"], uno["rows"]):
        assert left["tags"] == right["tags"], (left, right)
        if left["tags"]:  # The device menu also sizes to OS-provided endpoint names.
            assert abs(left["width"] - right["width"]) < 3 and abs(left["height"] - right["height"]) < 3, (left, right)


if __name__ == "__main__":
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
