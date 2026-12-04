"""Exercise the published RF decoder in a real desktop window."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

from hifi_fixture import stereo_fixture


def exercise_decoded_file(app, out, scratch, env, *, seeks_only=False):
    out.mkdir(parents=True, exist_ok=False)
    stereo = scratch / "stereo_RTL-1500000Hz_hifi_8.000msps.s16"
    stereo_fixture(stereo)
    preferences = scratch / "rf-seek-settings.json"
    preferences.write_text(json.dumps({"LanguageOverride": "en", "Theme": "Dark"}), encoding="utf-8")
    env = dict(env, CAPTURERACK_UNO_PREFERENCES=str(preferences), CAPTURERACK_WINDOW_SEEK_HIFI=str(stereo),
               CAPTURERACK_WINDOW_RF_DECODE="seek" if seeks_only else "1",
               CAPTURERACK_WINDOW_CHECK=str(out), CAPTURERACK_WINDOW_TEMP=str(scratch))
    with (out / "window.log").open("wb") as log:
        wm = subprocess.Popen(["openbox"], stdout=log, stderr=log) if env.get("CAPTURERACK_TEST_DUAL_DISPLAY") == "1" else None
        try:
            result = subprocess.run([app], env=env, stdout=log, stderr=log, timeout=210)
        finally:
            if wm:
                wm.terminate()
                wm.wait(timeout=5)
    if (error := out / "error.txt").exists():
        raise RuntimeError(error.read_text(encoding="utf-8-sig"))
    result.check_returncode()
    assert json.loads((out / "rf-seek.json").read_bytes())["stereoRelockedAtSample"] >= 30_400_000
    if not seeks_only:
        rows = json.loads((out / "rf-decode-window.json").read_bytes())
        assert [row["standard"] for row in rows] == ["NTSC", "PAL"]
        assert all(row["full"] > row["active"] and row["frames"] > 4 and row["waveform"] > 100 for row in rows)


def main(app, out, *, seeks_only=False):
    if os.environ.get("CAPTURERACK_TEST_DUAL_DISPLAY") == "1":
        from dual_display import configure
        configure()
    with tempfile.TemporaryDirectory() as hook:
        subprocess.run(["dotnet", "build", Path(__file__).with_name("WindowCheck.csproj"),
                        "-c", "Release", "-o", hook, f"-p:UnoRuntimeDirectory={app.parent}"], check=True)
        env = dict(os.environ, DOTNET_STARTUP_HOOKS=str(Path(hook) / "WindowCheck.dll"))
        exercise_decoded_file(app, out, Path(hook), env, seeks_only=seeks_only)


if __name__ == "__main__":
    main(*(Path(p).resolve() for p in sys.argv[1:]))
