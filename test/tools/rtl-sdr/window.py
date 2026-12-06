"""Exercise the Uno receiver with an explicit ABI fixture, or an operator-selected physical Blog V4."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from uno_recording_window.hifi_fixture import stereo_fixture
from verify_iq_flac import verify_iq_flac


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("app", type=Path)
    parser.add_argument("evidence", type=Path)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--fixture", action="store_true")
    source.add_argument("--hardware", action="store_true")
    args = parser.parse_args()
    app, evidence = args.app.resolve(), args.evidence.resolve()
    evidence.mkdir(parents=True, exist_ok=False)
    tools = Path(__file__).resolve().parent
    runtime = app.parent if (app.parent / "Uno.UI.dll").is_file() else app.parent.parent / "Resources"
    with tempfile.TemporaryDirectory(dir=evidence.parent) as temporary:
        scratch = Path(temporary)
        hook = scratch / "hook"
        subprocess.run(["dotnet", "build", tools.parent / "uno_recording_window" / "WindowCheck.csproj",
                        "-c", "Release", "-o", hook, f"-p:UnoRuntimeDirectory={runtime}"], check=True)
        env = dict(os.environ, DOTNET_STARTUP_HOOKS=str(hook / "WindowCheck.dll"),
                   CAPTURERACK_UNO_PREFERENCES=str(scratch / "preferences.json"),
                   CAPTURERACK_WINDOW_CHECK=str(evidence), CAPTURERACK_WINDOW_RTL="1")
        audio = scratch / "stereo_RTL-1500000Hz_hifi_8.000msps.s16"
        if supplied := os.environ.get("CAPTURERACK_WINDOW_RTL_AUDIO"):
            audio = Path(supplied).resolve(strict=True)
        else:
            stereo_fixture(audio)
        env["CAPTURERACK_WINDOW_RTL_AUDIO"] = str(audio)
        if args.fixture:
            env["CAPTURERACK_WINDOW_RTL_FIXTURE"] = "1"
            build = scratch / "fixture"
            subprocess.run(["cmake", "-S", tools, "-B", build], check=True)
            subprocess.run(["cmake", "--build", build, "--config", "Release"], check=True)
            libs = [p for p in build.rglob("*") if p.name in
                    ("rtl_fixture.dll", "librtl_fixture.dylib", "librtl_fixture.so")]
            [library] = libs
            env["CAPTURERACK_RTLSDR_LIBRARY"] = str(library)
        with (evidence / "window.log").open("wb") as log:
            subprocess.run([app], env=env, stdout=log, stderr=subprocess.STDOUT, check=True, timeout=150)
    if (evidence / "error.txt").exists():
        raise AssertionError((evidence / "error.txt").read_text())
    result = json.loads((evidence / "rtl-window.json").read_text())
    paths = [Path(p) for p in result["paths"]]
    assert len(set(paths)) == len(paths) == 2
    for p, report, progress in zip(paths, result["reports"], result["afterStop"], strict=True):
        assert p.parent == evidence and progress > 0
        data = p.read_bytes()
        assert 0 < len(data) == report["WrittenIqPairs"] * 2
        assert report == json.loads(Path(str(p) + ".json").read_text())
        assert report["Error"] is None and report["QueueOverflows"] == 0 and report["DeviceDroppedIqPairs"] is None
        if args.fixture:
            tone = bytes((192, 128, 128, 192, 64, 128, 128, 64))
            assert data == tone * (len(data) // len(tone))
    direct = Path(result["direct"])
    standalone = json.loads(Path(str(direct) + ".json").read_bytes())
    assert direct not in paths and direct.stat().st_size == standalone["WrittenIqPairs"] * 2
    assert standalone["WrittenIqPairs"] == standalone["ReceivedIqPairs"] > 0 and standalone["Error"] is None
    if args.fixture:
        assert direct.read_bytes() == tone * (direct.stat().st_size // len(tone))
    assert len(set(result["iqFlac"])) == 2
    for name in result["iqFlac"]:
        path = Path(name)
        assert path.parent == evidence and path.name.endswith("_IQ_1.024msps.flac")
        verify_iq_flac(path, fixture=args.fixture)
    assert all(result["hifi"][key] for key in ("overlap", "stereo", "loss", "relock"))
    assert [Path(p).suffix for p in result["hifi"]["files"]] == [".flac", ".flac", ".s16"]
    print(result)


if __name__ == "__main__":
    main()
