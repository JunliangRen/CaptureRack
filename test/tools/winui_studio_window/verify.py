"""Build and compare the real native studio windows from two independent source checkouts.

Usage: python verify.py BASELINE_CHECKOUT CANDIDATE_CHECKOUT EMPTY_EVIDENCE_DIRECTORY
Use disposable checkouts: each build uses the test entry point and an isolated settings file.
"""
import json
import os
from pathlib import Path
import subprocess
import sys


def exercise(checkout, output, background, *, rf=False, card=None, firewire=False):
    output.mkdir()
    firewire = firewire or os.environ.get('CAPTURERACK_WINDOW_FIREWIRE') == '1'
    if not rf and not card and not firewire:
        subprocess.run([sys.executable, Path(__file__).resolve().parents[1] / "create_uno_qc_fixtures.py", output / "fixtures"], check=True)
    binary = output / "app"
    targets = Path(__file__).with_name("Fixture.targets").resolve()
    # Substitute the device read alone. Each revision still runs its own timer, selectors and presentation.
    source = (checkout / "src/UI/CaptureRack.App/MainWindow.xaml.cs").read_text(encoding="utf-8-sig")
    sdk_read = "DeckLinkCapture.GetLockedVideoInputMode"
    assert source.count(sdk_read) == 1, "Locate the native idle status reader"
    fixture_source = output / "MainWindow.xaml.cs"
    fixture_source.write_text(source.replace(sdk_read, "ReadFixtureDeckLinkMode"), encoding="utf-8")
    subprocess.run(["dotnet", "publish", checkout / "src/UI/CaptureRack.App", "-c", "Release",
                    "-p:Platform=x64", "-r", "win-x64", "--self-contained", "-o", binary,
                    *(["-p:StudioCardCheck=true"] if card else []),
                    f"-p:StudioWindowFixtureSource={fixture_source}", f"-p:CustomAfterMicrosoftCommonTargets={targets}"], check=True)
    env = dict(os.environ, CAPTURERACK_STUDIO_CHECK=str(output),
               CAPTURERACK_EXPECT_BACKGROUND="1" if background else "0",
               CAPTURERACK_STUDIO_RF="1" if rf else "0")
    if firewire:
        env["CAPTURERACK_WINDOW_FIREWIRE"] = "1"
    if card:
        env["CAPTURERACK_STUDIO_CARD"] = card
    else:
        env.pop("CAPTURERACK_STUDIO_CARD", None)
    subprocess.run([binary / "CaptureRack.App.exe"], env=env, timeout=180, check=True)
    if (error := output / "error.txt").exists():
        raise AssertionError(error.read_text(encoding="utf-8-sig"))
    if env.get("CAPTURERACK_WINDOW_FIREWIRE") == "1":
        sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "uno_recording_window"))
        from verify_firewire import check_clips
        return check_clips(output)
    if card:
        result = json.loads((output / "card.json").read_bytes())
        if result["outcome"] == "close-requested":
            paths = list(map(Path, result["paths"]))
            assert len(set(paths)) == len(paths) == 3
            for path in paths:
                report = json.loads(path.with_suffix(".capture.json").read_text(encoding="utf-8-sig"))
                assert Path(report["file"]) == path and path.exists()
                for count in ("videoFrames", "audioSampleFrames"):
                    assert report["qc"]["decoded"][count] == report["capture"]["expected"][count]
                assert report["capture"]["expected"]["videoFrames"] > 0
            result["outcome"] = "clips-and-close-verified"
        return result
    result = "settings-window.json" if os.environ.get("CAPTURERACK_SETTINGS_CHECK") == "1" else "rf-window.json" if rf else "window.json"
    return json.loads((output / result).read_bytes())


def compare(before, after):
    assert set(before["geometry"]) == set(after["geometry"]) and len(before["geometry"]) == 8
    for control, original in before["geometry"].items():
        assert after["geometry"][control] == original, (control, original, after["geometry"][control])
    assert set(before["responsive"]) == {"650", "740", "830", "1110"}
    assert after["responsive"] == before["responsive"], (before["responsive"], after["responsive"])
    for state in (before, after):
        assert len(set(state["clips"])) == len(state["clips"]) == 2
        for path in map(Path, state["clips"]):
            report = json.loads(path.with_suffix(".capture.json").read_text(encoding="utf-8-sig"))
            capture, qc = report["capture"], report["qc"]
            assert Path(report["file"]) == path and qc["status"] == "Passed" and not qc["problems"]
            assert not capture["missingVideoFrames"] and not capture["captureError"]
            for metric in ("audioSampleFrames", "videoFrames"):
                assert capture["expected"][metric] == qc["decoded"][metric] > 0


if __name__ == "__main__":
    import argparse
    if sys.argv[1:2] == ["--decklink-device"]:
        hardware = argparse.ArgumentParser(description="Check consecutive native DeckLink recordings and closing during a third clip.")
        hardware.add_argument("--decklink-device", required=True)
        hardware.add_argument("checkout", type=Path)
        hardware.add_argument("evidence", type=Path)
        args = hardware.parse_args()
        result = exercise(args.checkout.resolve(), args.evidence.resolve(), True, card=args.decklink_device)
        print(json.dumps(result, ensure_ascii=False))
        sys.exit(0 if result["outcome"] == "clips-and-close-verified" else 2)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("evidence", type=Path)
    parser.add_argument("--rf", action="store_true", help="compare the RF controls and calibrated waveforms")
    parser.add_argument("--firewire", action="store_true", help="compare native DV, TS188 and TS192 recording and preview")
    parser.add_argument("--baseline-background-qc", action="store_true", help="baseline already finalizes QC in the background")
    parser.add_argument("--uno-scopes", type=Path, help="compare native RF planes against a generated-CVBS Uno window run")
    args = parser.parse_args()
    baseline, candidate, evidence = (p.resolve() for p in (args.baseline, args.candidate, args.evidence))
    if baseline == candidate:
        raise ValueError("Supply two independent source checkouts")
    evidence.mkdir(parents=True, exist_ok=False)
    if args.firewire:
        before = exercise(baseline, evidence / "before", True, firewire=True)
        after = exercise(candidate, evidence / "after", True, firewire=True)
        assert before == after, (before, after)
        print("Verified two native recordings and continuing preview for each of DV, TS188 and TS192.")
        sys.exit(0)
    if args.rf:
        before = exercise(baseline, evidence / "before", True, rf=True)
        after = exercise(candidate, evidence / "after", True, rf=True)
        assert before == after, "Native RF geometry, playhead, ADC trace or FFT changed"
        for standard in ("pal", "ntsc"):
            def scope(folder):
                return json.loads((evidence / folder / (standard + ".json")).read_bytes())
            assert scope("before") == scope("after"), standard + " paused field or Y/U/V waveform changed"
            if args.uno_scopes:
                uno = json.loads((args.uno_scopes / (standard + ".json")).read_bytes())
                assert {key: scope("after")[key] for key in ("anchor", "rows")} == uno, standard + " native/Uno field or Y/U/V waveform differs"
        print("Native RF geometry, paused field and waveform parity verified.")
        sys.exit(0)
    compare(exercise(baseline, evidence / "before", args.baseline_background_qc), exercise(candidate, evidence / "after", True))
    for name in ("settings-window.json", "settings-matched.json", "instruments.json", "scope-labels.json", "instrument-captions.json", "interactions.json", "camera-formats.json", "decklink-routing.json", "decklink-vanc.json", "decklink-idle.json"):
        assert json.loads((evidence / "before" / name).read_bytes()) == json.loads((evidence / "after" / name).read_bytes()), name
    def profiles(folder):
        return json.loads((evidence / folder / "profiles.json").read_bytes())
    def configuration(folder):
        return json.loads((evidence / folder / "configuration.json").read_bytes())
    assert configuration("before") == configuration("after"), "Native appearance or QC results changed"
    assert profiles("before") == profiles("after"), "Native recording profiles changed"
    print("Native recording profiles, studio geometry, commands and two recordings verified.")
