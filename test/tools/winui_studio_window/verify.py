"""Build and compare the real native studio windows from two independent source checkouts.

Usage: python verify.py BASELINE_CHECKOUT CANDIDATE_CHECKOUT EMPTY_EVIDENCE_DIRECTORY
Use disposable checkouts: each build uses the test entry point and an isolated settings file.
"""
import json
import os
from pathlib import Path
import subprocess
import sys


def exercise(checkout, output, background):
    output.mkdir()
    binary = output / "app"
    targets = Path(__file__).with_name("Fixture.targets").resolve()
    subprocess.run(["dotnet", "publish", checkout / "src/UI/CaptureRack.App", "-c", "Release",
                    "-p:Platform=x64", "-r", "win-x64", "--self-contained", "-o", binary,
                    f"-p:CustomAfterMicrosoftCommonTargets={targets}"], check=True)
    env = dict(os.environ, CAPTURERACK_STUDIO_CHECK=str(output),
               CAPTURERACK_EXPECT_BACKGROUND="1" if background else "0")
    subprocess.run([binary / "CaptureRack.App.exe"], env=env, timeout=180, check=True)
    if (error := output / "error.txt").exists():
        raise AssertionError(error.read_text(encoding="utf-8-sig"))
    return json.loads((output / "window.json").read_text(encoding="utf-8-sig"))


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
    baseline, candidate, evidence = (Path(arg).resolve() for arg in sys.argv[1:])
    if baseline == candidate:
        raise ValueError("Supply two independent source checkouts")
    evidence.mkdir(parents=True, exist_ok=False)
    compare(exercise(baseline, evidence / "before", False), exercise(candidate, evidence / "after", True))
    print("Native studio geometry, commands and two recordings verified.")
