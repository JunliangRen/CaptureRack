"""Run the Linux Uno camera inspector against real /dev and two isolated V4L2 catalogs."""
import json
import os
from pathlib import Path
import subprocess
import sys


def main(app, evidence, hook=None):
    evidence.mkdir(parents=True, exist_ok=False)
    tools = Path(__file__).resolve().parents[1]
    if hook is None:
        hook_dir = evidence / "hook"
        hook = hook_dir / "WindowCheck.dll"
        subprocess.run(["dotnet", "build", tools / "uno_recording_window/WindowCheck.csproj", "-c", "Release",
                    "-o", hook_dir, f"-p:UnoRuntimeDirectory={app.parent}"], check=True)
    for mode in ("real", "empty", "fixture"):
        case = evidence / mode
        case.mkdir()
        if mode == "fixture":
            subprocess.run(["cc", "-std=gnu11", "-Wall", "-Wextra", "-Werror", "-shared", "-fPIC",
                            tools / "v4l2/catalog.c", "-o", case / "catalog.so"], check=True)
        env = dict(os.environ, DOTNET_STARTUP_HOOKS=str(hook),
                   CAPTURERACK_WINDOW_V4L2=mode, CAPTURERACK_WINDOW_CHECK=str(case),
                   CAPTURERACK_UNO_PREFERENCES=str(case / "settings.json"))
        cmd = [str(app)]
        if mode != "real":
            mounts = ["--ro-bind", "/", "/", "--dev", "/dev", "--bind", "/dev/shm", "/dev/shm",
                      "--bind", str(case), str(case), "--bind", "/tmp", "/tmp"]
            if mode == "fixture":
                for source, target in (("null", "video199"), ("zero", "video198"), ("null", "video197")):
                    mounts.extend(["--ro-bind", "/dev/" + source, "/dev/" + target])
            cmd = ["bwrap", "--die-with-parent", *mounts, "--", *cmd]
        with (case / "window.log").open("wb") as log:
            subprocess.run(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, timeout=120, check=True)
        if (case / "error.txt").exists():
            raise AssertionError((case / "error.txt").read_text())
        result = json.loads((case / "v4l2-window.json").read_bytes())
        assert result["mode"] == mode and (mode == "real" or result["count"] == int(mode == "fixture")), result
        print(result, flush=True)


if __name__ == "__main__":
    main(*(Path(arg).resolve() for arg in sys.argv[1:]))
