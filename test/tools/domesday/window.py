"""Verify two independent 40 MSPS ramp files in one Uno Domesday receiver session."""
import argparse
import json
import os
from pathlib import Path
import shlex
import subprocess
import sys
import tempfile


def build_fixture(directory):
    suffix = ".dylib" if sys.platform == "darwin" else ".so"
    library = directory / ("libddd-fixture" + suffix)
    flags = subprocess.check_output(["pkg-config", "--cflags", "libusb-1.0"], text=True)
    subprocess.run(["cc", "-dynamiclib" if sys.platform == "darwin" else "-shared", "-O2", "-fPIC",
                    *shlex.split(flags), str(Path(__file__).with_name("fixture.c")), "-o", library], check=True)
    return library


def check_files(paths, direct=False):
    session = None
    for path in paths:
        read = lambda suffix: json.loads(Path(str(path) + suffix).read_bytes())
        fifo, ramp = read(".fifo.json"), read(".ramp.json")
        assert path.name.startswith("Side_03_CaptureRack_") and path.name.endswith("_TestData_DdD_40.000msps.flac"), path
        assert path.is_file() and fifo["Error"] is None
        assert fifo["InputSamples"] == fifo["WrittenSamples"] == ramp["VerifiedFileSamples"] == ramp["Live"]["Samples"] > 0
        assert fifo["ValidIntervals"] > 0 and not any(fifo[key] for key in
            ("DroppedSamples", "OverflowEvents", "PollingDisabled", "MissedIntervals", "CounterSaturated"))
        assert fifo["Source"]["SampleRateHz"] == 40_000_000 and fifo["Source"]["FirmwareRelease"] == "3.2.0"
        assert fifo["Source"]["TestMode"] and (bool(fifo["PreviewSessionId"]) != direct)
        tags = json.loads(subprocess.check_output(
            ["ffprobe", "-v", "error", "-show_entries", "format_tags", "-of", "json", str(path)]))["format"]["tags"]
        source = fifo["Source"]
        expected = {"RF_SOURCE": "Domesday Duplicator", "RF_SAMPLE_RATE_HZ": "40000000",
                    "DDD_SAMPLE_RATE_HZ": str(source["SampleRateHz"]),
                    "DDD_HARDWARE_SAMPLE_RATE_HZ": str(source["HardwareSampleRateHz"]),
                    "DDD_DECIMATION": str(source["Decimation"]), "DDD_TEST_MODE": "true",
                    "DDD_SOFTWARE_DECIMATION": str(source["SoftwareDecimation"]),
                    "DDD_FIRMWARE_RELEASE": source["FirmwareRelease"]}
        for key, field in [("DDD_FIRMWARE_VERSION", "Fx3Commit"), ("DDD_GATEWARE_VERSION", "GatewareCommit")]:
            if source[field] is not None:
                expected[key] = source[field]
        assert all(tags.get(key) == value for key, value in expected.items()), (path, expected, tags)
        assert session is None or session == fifo["PreviewSessionId"]
        session = fifo["PreviewSessionId"]
    assert len(set(paths)) == (1 if direct else 2)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("app", type=Path)
    parser.add_argument("evidence", type=Path)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--hardware", action="store_true")
    source.add_argument("--fixture", action="store_true")
    args = parser.parse_args()
    app, out = args.app.resolve(), args.evidence.resolve()
    out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(dir=out.parent) as tmp:
        scratch = Path(tmp)
        hook = scratch / "hook"
        subprocess.run(["dotnet", "build", Path(__file__).resolve().parents[1] / "uno_recording_window/WindowCheck.csproj",
                        "-c", "Release", "-o", hook, f"-p:UnoRuntimeDirectory={app.parent}"], check=True)
        exercise_receiver(app, out, scratch, dict(os.environ, DOTNET_STARTUP_HOOKS=str(hook / "WindowCheck.dll")), args.fixture)


def exercise_receiver(app, out, scratch, base_env, fixture):
    preferences = scratch / "preferences.json"
    preferences.write_text(json.dumps({"LanguageOverride": "en"}), encoding="utf-8")
    env = dict(base_env, CAPTURERACK_UNO_PREFERENCES=str(preferences),
               CAPTURERACK_WINDOW_CHECK=str(out), CAPTURERACK_WINDOW_DDD="1")
    if fixture:
        env["CAPTURERACK_DOMESDAY_LIBUSB"] = str(build_fixture(scratch))
    with (out / "window.log").open("wb") as log:
        subprocess.run([app], env=env, stdout=log, stderr=log, check=True, timeout=180)
    if (out / "error.txt").exists():
        raise AssertionError((out / "error.txt").read_text(encoding="utf-8-sig"))
    if fixture:
        profile = json.loads(preferences.read_bytes())["Rf"]
        assert profile["DeviceKey"].startswith("ddd:") and profile["DddRateMsps"] == 10
        assert profile["Sw401"] and profile["TestRamp"] and profile["FormatIndex"] == 2
        assert profile["PreviewTypeIndex"] == 4 and profile["VhsStandardIndex"] == 1, profile
        for phase in ("absent", "returned", "file"):
            check_env = dict(env, CAPTURERACK_DDD_RESTORE=phase)
            if phase == "absent":
                check_env["CAPTURERACK_FIXTURE_DDD_ABSENT"] = "1"
            with (out / f"{phase}.log").open("wb") as log:
                subprocess.run([app], env=check_env, stdout=log, stderr=log, check=True, timeout=90)
            state = json.loads(preferences.read_bytes())["Rf"]
            expected = profile["DeviceKey"] if phase == "absent" else "rf:playback"
            assert state == dict(profile, DeviceKey=expected), (phase, state, profile)
    result = json.loads((out / "ddd-window.json").read_bytes())
    check_files([Path(result["direct"])], direct=True)
    assert result["overlap"] and min(result["afterStop"]) > 0
    check_files([Path(p) for p in result["paths"]])


if __name__ == "__main__":
    main()
