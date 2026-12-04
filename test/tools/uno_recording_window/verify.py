"""Exercise the two-clip encoded recording flow in a published Uno desktop window."""

from array import array
import json
import math
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def check_carrier(samples, expected):
    # The 330/550 Hz tones wrap at half a cycle in the generator's 50 ms table.
    # Measure spectral power in a sustained 100 ms window, including neighboring
    # bins. A gate transition or AAC priming can introduce extra zero crossings.
    blocks = (samples[i:i + 4800] for i in range(0, len(samples) - 4799, 4800))
    block = max(blocks, key=lambda b: sum(x * x for x in b))

    def power(hz):
        coeff = 2 * math.cos(2 * math.pi * hz / 48000)
        prev = prev2 = 0.0
        for value in block:
            prev, prev2 = value + coeff * prev - prev2, prev
        return prev * prev + prev2 * prev2 - coeff * prev * prev2

    peaks = sorted(((sum(power(hz + offset) for offset in (-10, 0, 10)), hz)
                    for hz in (330, 440, 550, 660, 880, 1100)), reverse=True)
    assert peaks[0][1] == expected and peaks[0][0] > 4 * peaks[1][0], (expected, peaks)
    return peaks[0][1]


def check_clip(movie, *, prores=False):
    def load(path):
        return json.loads(path.read_text(encoding="utf-8-sig"))

    report = load(movie.with_suffix(".capture.json"))
    encoding = load(Path(str(movie) + ".encoding.json"))
    capture, qc = report["capture"], report["qc"]
    assert Path(report["file"]) == movie and qc["status"] == "Passed", report
    assert capture.get("captureError") is None and not capture["missingVideoFrames"] and not capture["noInputFrames"], capture
    assert encoding["error"] is None and encoding["queueRejectedPackets"] == 0, encoding
    probe = subprocess.check_output(["ffprobe", "-v", "error", "-count_frames", "-show_streams", "-of", "json", movie])
    video, audio = json.loads(probe)["streams"]
    assert audio["channels"] == 8
    if prores:
        assert video["codec_name"] == "prores" and video["profile"] == "LT"
        assert audio["codec_name"] == "aac" and audio["profile"] == "LC" and encoding["audioTargetKbps"] == 320
    else:
        assert video["codec_name"] == "ffv1" and audio["codec_name"] == "pcm_s16le"
    if not prores:
        assert all(abs(float(stream["start_time"])) <= .001 for stream in (video, audio))
    frames = int(video["nb_read_frames"])
    assert frames == capture["expected"]["videoFrames"] == qc["decoded"]["videoFrames"] == encoding["captureVideoPackets"]
    pcm = array("h")
    pcm.frombytes(subprocess.check_output(["ffmpeg", "-v", "error", "-i", movie, "-map", "0:a:0", "-f", "s16le", "-"]))
    if sys.byteorder == "big":
        pcm.byteswap()
    assert len(pcm) == 8 * qc["decoded"]["audioSampleFrames"]
    delta = len(pcm) // 8 - capture["expected"]["audioSampleFrames"]
    assert abs(delta) <= (2048 if prores else 0), delta
    carriers = []
    for channel, expected in enumerate((440, 660, 880, 1100, 330, 550, 0, 0)):
        samples = pcm[channel::8]
        if expected == 0:
            assert max(map(abs, samples)) <= (8 if prores else 0), f"unexpected PCM on channel {channel + 1}"
            carriers.append(0)
            continue
        if prores and channel == 3:
            # 7.1 AAC low-passes its LFE channel; the source's 1.1 kHz tone lies outside that band.
            assert max(map(abs, samples)) < 1800, "unexpected full-band signal on LFE"
            carriers.append(None)
            continue
        carriers.append(check_carrier(samples, expected))
    return dict(file=movie.name, video_frames=frames, pcm_sample_frames=len(pcm) // 8, channels_hz=carriers,
                queue_peak_packets=encoding["queuePeakPackets"], queue_peak_bytes=encoding["queuePeakBytes"],
                rejected_packets=encoding["queueRejectedPackets"], max_encoder_write_ms=encoding["longestEncoderWriteMilliseconds"])


def main(app, evidence):
    evidence.mkdir(parents=True, exist_ok=False)
    runtime = app.parent
    if not (runtime / "Uno.UI.dll").is_file():
        runtime = runtime.parent / "Resources"
    assert (runtime / "Uno.UI.dll").is_file(), runtime
    with tempfile.TemporaryDirectory(dir=evidence.parent) as folder:
        hook = Path(folder) / "WindowCheck.dll"
        alias = Path(folder) / "recordings-alias"
        try:
            alias.symlink_to(evidence, target_is_directory=True)
        except OSError as error:
            if os.name != "nt" or error.winerror not in (5, 1314):
                raise
            subprocess.run(["powershell", "-NoProfile", "-NonInteractive", "-Command",
                            "New-Item -ItemType Junction -Path $env:QC_ALIAS -Target $env:QC_TARGET -ErrorAction Stop | Out-Null"],
                           env=dict(os.environ, QC_ALIAS=str(alias), QC_TARGET=str(evidence)), check=True)
        prior = Path(folder) / "prior.mov"
        subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=s=96x64:r=25",
                        "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-t", "0.2", "-c:v", "mpeg4",
                        "-c:a", "pcm_s16le", str(prior)], check=True)
        subprocess.run(["dotnet", "build", Path(__file__).with_name("WindowCheck.csproj"), "-c", "Release",
                        "-o", folder, f"-p:UnoRuntimeDirectory={runtime}"], check=True)
        if sys.platform == "darwin":
            # Publish a separate acceptance bundle. The unmodified distribution bundle
            # is exercised through its native file panel, receiver controls and recording UI.
            publish = Path(folder) / "publish"
            repo = Path(__file__).resolve().parents[3]
            subprocess.run(["dotnet", "publish", repo / "src/UI/CaptureRack.Uno", "-c", "Release",
                            "-f", "net11.0-desktop", "-r", "osx-arm64", "--self-contained",
                            "-p:PackageFormat=app", "-o", publish,
                            f"-p:CustomAfterMicrosoftCommonTargets={Path(__file__).with_name('MacFixture.targets').resolve()}",
                            f"-p:StudioWindowCheckAssembly={hook}"], check=True)
            app, = publish.glob("*.app/Contents/MacOS/" + app.name)
        preferences = {"LanguageOverride": os.environ.get("CAPTURERACK_CAPTURE_LANGUAGE", "en"), "Theme": "Dark"}
        if os.environ.get("CAPTURERACK_CAPTURE_LAYOUT") == "1":
            preferences["WorkspaceLayout"] = "Focus"
        (evidence / "settings.json").write_text(json.dumps(preferences), encoding="utf-8")
        subprocess.run([sys.executable, Path(__file__).resolve().parents[1] / "create_uno_qc_fixtures.py", evidence / "fixtures"], check=True)
        env = dict(os.environ, DOTNET_STARTUP_HOOKS=str(hook), CAPTURERACK_WINDOW_CHECK=str(evidence),
                   CAPTURERACK_UNO_PREFERENCES=str(evidence / "settings.json"),
                   CAPTURERACK_WINDOW_PRIOR_MOV=str(prior), CAPTURERACK_WINDOW_DIRECTORY_ALIAS=str(alias))
        if sys.platform == "darwin":
            env.pop("DOTNET_STARTUP_HOOKS")
            if not os.environ.get("CAPTURERACK_CAPTURE_LAYOUT"):
                case = evidence / "camera"
                case.mkdir()
                library = Path(folder) / "libfixture.dylib"
                fixture = Path(__file__).resolve().parents[1] / "mac/camera_fixture.c"
                subprocess.run(["cc", "-Wall", "-Wextra", "-Werror", "-dynamiclib", fixture, "-o", library], check=True)
                prefs = case / "settings.json"
                prefs.write_text(json.dumps(preferences), encoding="utf-8")
                with (case / "window.log").open("wb") as log:
                    subprocess.run([app], env=dict(env, CAPTURERACK_WINDOW_CHECK=str(case),
                                   CAPTURERACK_WINDOW_AVCAMERA=str(library), CAPTURERACK_UNO_PREFERENCES=str(prefs)),
                                   stdout=log, stderr=subprocess.STDOUT, timeout=180, check=True)
                subprocess.run([sys.executable, fixture.with_name("verify_camera_clips.py"), case], check=True)
                assert json.loads((case / "camera-catalog.json").read_bytes()) == {"requests": 2, "cameras": 2}
        try:
            with (evidence / "window.log").open("wb") as log:
                subprocess.run([app], env=env, stdout=log, stderr=subprocess.STDOUT, timeout=210, check=True)
        except (subprocess.SubprocessError, OSError):
            for filename in ("window.log", "error.txt"):
                diagnostic = evidence / filename
                if diagnostic.exists():
                    print(diagnostic.read_text(errors="replace")[-4000:], file=sys.stderr)
            raise
    error = evidence / "error.txt"
    if error.exists():
        raise AssertionError(error.read_text(encoding="utf-8-sig"))
    if os.environ.get("CAPTURERACK_CAMERA_DEVICE"):
        state = json.loads((evidence / "camera-window.json").read_bytes())
        assert state["shown"] >= 35 and len(set(state["clips"])) == 2
        reports = list(evidence.glob("*.recording.json"))
        assert len(reports) == 3, reports
        paths = set()
        for report_file in reports:
            report = json.loads(report_file.read_bytes())
            path = evidence / report["fileName"]
            paths.add(path)
            assert report["error"] is None and report["writerRejectedPackets"] == 0, report
            assert path.stat().st_size == report["fileBytes"]
            frames = subprocess.check_output(["ffprobe", "-v", "error", "-count_frames", "-select_streams", "v:0",
                                              "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", path])
            assert int(frames.strip()) == report["videoCounts"]["writtenPackets"] >= 10, (path, frames, report)
        assert set(map(Path, state["clips"])) < paths
        return
    if os.environ.get("CAPTURERACK_SETTINGS_CHECK") == "1":
        assert (evidence / "settings-window.json").is_file() and (evidence / "configuration.json").is_file()
        return
    if os.environ.get("CAPTURERACK_CAPTURE_LAYOUT") == "1":
        names = ["test-signal", "rf-file", "rf-receiver"]
        if os.environ.get("CAPTURERACK_CAPTURE_LANGUAGE") == "zh-Hans":
            names.extend(["preview-menu", "preview", "recording", "after-qc", "loss"])
        for source in names:
            assert (evidence / (source + ".bmp")).stat().st_size > 1024
        return
    state = json.loads((evidence / "window.json").read_text())
    paths = [Path(name) for name in state["files"]]
    assert len(set(paths)) == len(paths) == 2 and all(p.parent == evidence for p in paths)
    saved = json.loads((evidence / "settings.json").read_bytes())
    assert saved["SoftwareEncoding"] and saved["CustomEncoding"]["Output"] == 6 and saved["CustomEncoding"]["AudioCodec"] == 2, saved
    assert (saved["Theme"], saved["LanguageOverride"]) == ("Dark", "en"), saved
    checks = [check_clip(path, prores=index == 1) for index, path in enumerate(paths)]
    (evidence / "verified.json").write_text(json.dumps(checks, indent=2))
    print(checks)


if __name__ == "__main__":
    main(*(Path(arg).resolve() for arg in sys.argv[1:]))
