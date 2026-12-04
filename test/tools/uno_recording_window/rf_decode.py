"""Exercise the published RF decoder in a real desktop window."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def main(app, out):
    if os.environ.get("CAPTURERACK_TEST_DUAL_DISPLAY") == "1":
        from dual_display import configure
        configure()
    out.mkdir(parents=True, exist_ok=False)
    with tempfile.TemporaryDirectory() as hook:
        subprocess.run(["dotnet", "build", Path(__file__).with_name("WindowCheck.csproj"),
                        "-c", "Release", "-o", hook, f"-p:UnoRuntimeDirectory={app.parent}"], check=True)
        preferences = Path(hook) / "settings.json"
        preferences.write_text(json.dumps({"LanguageOverride": "en", "Theme": "Dark"}), encoding="utf-8")
        env = dict(os.environ, CAPTURERACK_UNO_PREFERENCES=str(preferences), DOTNET_STARTUP_HOOKS=str(Path(hook) / "WindowCheck.dll"),
                   CAPTURERACK_WINDOW_RF_DECODE="1", CAPTURERACK_WINDOW_CHECK=str(out), CAPTURERACK_WINDOW_TEMP=hook)
        with (out / "window.log").open("wb") as log:
            wm = subprocess.Popen(["openbox"], stdout=log, stderr=log) if env.get("CAPTURERACK_TEST_DUAL_DISPLAY") == "1" else None
            try:
                subprocess.run([app], env=env, stdout=log, stderr=log, check=True, timeout=210)
            finally:
                if wm:
                    wm.terminate()
                    wm.wait(timeout=5)
    if (out / "error.txt").exists():
        raise RuntimeError((out / "error.txt").read_text())
    result = json.loads((out / "rf-decode-window.json").read_bytes())
    assert [row["standard"] for row in result] == ["NTSC", "PAL"]
    assert all(row["full"] > row["active"] and row["frames"] > 4 and row["waveform"] > 100 for row in result)


if __name__ == "__main__":
    main(*(Path(p).resolve() for p in sys.argv[1:]))
