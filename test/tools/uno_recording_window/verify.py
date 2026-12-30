"""Exercise the two-clip encoded recording flow in a published Uno desktop window."""

from array import array
import json
import math
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def check_capture_restore(app, evidence, env):
    case = evidence / "cold-start"
    case.mkdir()
    prefs = case / "settings.json"
    for phase in ("save", "load", "fallback"):
        if phase == "fallback":
            profile = json.loads(prefs.read_bytes())
            profile.update(CaptureBackendId="device.retired", TestSignalScenario="retired-scenario")
            prefs.write_text(json.dumps(profile), encoding="utf-8")
        with (case / f"{phase}.log").open("wb") as log:
            subprocess.run([app], env=dict(env, CAPTURERACK_WINDOW_CHECK=str(case), CAPTURERACK_UNO_PREFERENCES=str(prefs),
                CAPTURERACK_WINDOW_RESTORE=phase), stdout=log, stderr=log, check=True, timeout=60)
        if (case / "error.txt").exists():
            raise AssertionError((case / "error.txt").read_text(encoding="utf-8-sig"))
        result = json.loads((case / f"restore-{phase}.json").read_bytes())
        saved = json.loads(prefs.read_bytes())
        if phase == "fallback":
            assert result == {"folder": "", "label": "", "scenario": 0}, result
            assert saved["CaptureBackendId"] == "device.retired"
            assert saved["OutputFolder"] == saved["RecordingLabel"] == ""
            continue
        assert result == {"folder": str(case / "磁带 A"), "label": "卷 2", "scenario": 2}, result
        assert saved["CaptureBackendId"] == ("windows.signalcapture" if phase == "save" else "builtin.test-signal")
        assert saved["OutputFolder"] == result["folder"] and saved["RecordingLabel"] == result["label"]
        assert saved["TestSignalScenario"] == "MultiChannel"

    for phase in ("read-failure", "read-recovery"):
        check = case / phase
        check.mkdir()
        broken = check / "settings.json"
        broken.write_bytes(b"{")
        with (check / "window.log").open("wb") as log:
            subprocess.run([app], env=dict(env, CAPTURERACK_WINDOW_CHECK=str(check),
                CAPTURERACK_UNO_PREFERENCES=str(broken), CAPTURERACK_WINDOW_RESTORE=phase),
                stdout=log, stderr=subprocess.STDOUT, timeout=120, check=True)
        if (error := check / "error.txt").exists():
            raise AssertionError(error.read_text(encoding="utf-8-sig"))
        info = json.loads((check / "read.json").read_bytes())
        assert info["detail"] and info["title"]
        if phase == "read-failure":
            assert broken.read_bytes() == b"{"
        else:
            assert json.loads(broken.read_bytes())["RecordingLabel"] == info["label"] == "Recovered settings"

    recovery = case / "write-failure"
    blocked_path = recovery / "settings.json"
    blocked_path.mkdir(parents=True)
    with (recovery / "window.log").open("wb") as log:
        subprocess.run([app], env=dict(env, CAPTURERACK_WINDOW_CHECK=str(recovery),
            CAPTURERACK_UNO_PREFERENCES=str(blocked_path), CAPTURERACK_WINDOW_RESTORE="write-failure"),
            stdout=log, stderr=subprocess.STDOUT, timeout=60, check=True)
    if (error := recovery / "error.txt").exists():
        raise AssertionError(error.read_text(encoding="utf-8-sig"))
    result = json.loads((recovery / "recovery.json").read_bytes())
    assert result["theme"] == json.loads(blocked_path.read_bytes())["Theme"], result
    assert result["rfWarning"] == result["monitorWarning"], result

    rf_settings = dict(DeviceKey="rf:playback", RtlCustomFrequency=True, RtlFrequencyHz=1600000, RtlCustomRate=True,
                       RtlSampleRateHz=1150000, RtlModeIndex=1, RtlVgaIndex=4, PreviewDecodeThreads=2,
                       FieldViewIndex=0, FullRaster=True)
    cases = [
        (dict(PreviewTypeIndex=5, PalPreview=True), ("SVhs", "Pal", "None", "Standard")),
        (dict(PreviewTypeIndex=2, BetaProfileIndex=2, BetaMonitorAudio=False), ("Betamax", "Ntsc", "None", "SuperBeta")),
        (dict(PreviewTypeIndex=3, LdTrackIndex=1), ("LaserDisc", "Ntsc", "LaserDiscDigitalPcm", "Standard")),
    ]
    for settings, (fmt, standard, audio, beta) in cases:
        prefs.write_text(json.dumps(dict(CaptureBackendId="windows.signalcapture", Rf=dict(rf_settings, **settings))), encoding="utf-8")
        result_path = case / "restore-rf-profile.json"
        result_path.unlink(missing_ok=True)
        with (case / f"{fmt}.log").open("wb") as log:
            subprocess.run([app], env=dict(env, CAPTURERACK_WINDOW_CHECK=str(case), CAPTURERACK_UNO_PREFERENCES=str(prefs),
                CAPTURERACK_WINDOW_RESTORE="rf-profile"), stdout=log, stderr=log, check=True, timeout=90)
        if (error := case / "error.txt").exists():
            raise AssertionError(error.read_text(encoding="utf-8-sig"))
        result = json.loads(result_path.read_bytes())
        (case / f"restore-{fmt}.json").write_text(json.dumps(result), encoding="utf-8")
        assert result == dict(format=fmt, standard=standard, audio=audio, beta=beta, threads=2, field=0, raster=1), result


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
        assert video["codec_name"] == "ffv1" and audio["codec_name"] == "flac"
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


def verify_named_card(evidence, name):
    from verify_decklink import verify_card_clips

    card = json.loads((evidence / "card.json").read_bytes())
    assert card["Name"] == name, card
    if card["outcome"] in ("no-input", "no-detected-mode"):
        assert not card["paths"], card
        return card["outcome"]
    assert card["outcome"] == "recorded", card
    return verify_card_clips(evidence, card, name, 2)


def run_named_card(app, evidence, env, name):
    with (evidence / "window.log").open("wb") as log:
        result = subprocess.run([app], env=dict(env, CAPTURERACK_WINDOW_CHECK=str(evidence),
                                CAPTURERACK_WINDOW_DECKLINK_DEVICE=name), stdout=log, stderr=subprocess.STDOUT, timeout=210)
    if (error := evidence / "error.txt").exists():
        raise RuntimeError(error.read_text(encoding="utf-8-sig"))
    result.check_returncode()
    outcome = verify_named_card(evidence, name)
    print(f"{name}: {outcome} ({evidence / 'card.json'})")
    return outcome


def check_decklink_window(app, evidence, env, folder):
    repo = Path(__file__).resolve().parents[3]
    mac = sys.platform == "darwin"
    library = folder / ("decklink-fixture.dylib" if mac else "decklink-fixture.so")
    sdk = repo / "third_party/decklink/16.0" / ("Mac" if mac else "Linux")
    subprocess.run(["c++", "-std=c++17", "-O2", "-fPIC", "-dynamiclib" if mac else "-shared",
                    "-I", sdk, repo / "test/tools/decklink/WindowDevice.cpp",
                    repo / "src/Capture/CaptureCards/CaptureRack.DeckLink/Unix/DeckLinkCatalog.cpp",
                    *(["-framework", "CoreFoundation"] if mac else []), "-pthread", "-o", library], check=True)
    case = evidence / "decklink"
    case.mkdir()
    prefs = case / "settings.json"
    prefs.write_text(json.dumps({"LanguageOverride": "en", "DeckLink": {
        "VideoFormat": int.from_bytes(b"2vuy", "big"), "ModeSelected": True, "ModeId": int.from_bytes(b"palp", "big")}}))
    with (case / "window.log").open("wb") as log:
        subprocess.run([app], env=dict(env, CAPTURERACK_WINDOW_CHECK=str(case), CAPTURERACK_WINDOW_DECKLINK=str(library),
                       CAPTURERACK_UNO_PREFERENCES=str(prefs)), stdout=log, stderr=subprocess.STDOUT, timeout=150, check=True)
    if (error := case / "error.txt").is_file():
        raise AssertionError(error.read_text(encoding="utf-8-sig"))
    named = evidence / "decklink-named"
    named.mkdir()
    result = run_named_card(app, named, dict(env, CAPTURERACK_WINDOW_DECKLINK=str(library),
                            CAPTURERACK_UNO_PREFERENCES=str(named / "settings.json")), "Studio SDK fixture")
    assert result == "valid-input", result
    named_reports = [json.loads(path.read_bytes()) for path in named.glob("*.capture.json")]
    assert len(named_reports) == 2 and all(report["qc"]["decoded"]["audioSampleFrames"] > 0 for report in named_reports)
    paths = json.loads((case / "decklink-window.json").read_bytes())
    assert len(set(paths)) == len(paths) == 2
    for index, name in enumerate(paths):
        path = Path(name)
        codecs = subprocess.check_output(["ffprobe", "-v", "error", "-show_entries", "stream=codec_name",
                                          "-of", "csv=p=0", path], text=True).splitlines()
        assert codecs == [["rawvideo", "pcm_s16le"], ["ffv1", "pcm_s16le"]][index], codecs
        assert Path(str(path) + ".encoding.json").is_file() == (index == 1)
        report = json.loads(path.with_suffix(".capture.json").read_bytes())
        capture, qc = report["capture"], report["qc"]
        assert (capture["device"], capture["driver"], capture["videoSource"], capture["audioSource"]) == (
            "Studio SDK fixture", "Blackmagic DeckLink API 16.0.0", "HDMI", "Embedded"), capture
        assert qc["status"] == "Passed" and not capture["noInputFrames"] and not capture["missingVideoFrames"], report
        count = capture["expected"]["videoFrames"]
        assert count >= 8 and count == capture["validVideoFrames"] == qc["decoded"]["videoFrames"]
        assert count * 1920 == capture["expected"]["audioSampleFrames"] == qc["decoded"]["audioSampleFrames"]
        video = subprocess.check_output(["ffmpeg", "-v", "error", "-i", path, "-map", "0:v:0", "-pix_fmt", "uyvy422", "-f", "rawvideo", "-"])
        pcm = subprocess.check_output(["ffmpeg", "-v", "error", "-i", path, "-map", "0:a:0", "-f", "s16le", "-"])
        assert len(video) == count * 512 and len(pcm) == count * 1920 * 4
        first = int.from_bytes(pcm[:2], "little") * pow(257, -1, 65536) % 65536
        for n in range(count):
            value = (first + n) & 255
            assert video[n * 512:(n + 1) * 512] == bytes([value]) * 512
            sample = ((first + n) * 257 % 65536).to_bytes(2, "little")
            assert pcm[n * 7680:(n + 1) * 7680] == sample * 3840
    depth_path = Path(json.loads((case / "decklink-depth.json").read_bytes()))
    depth_report = json.loads(depth_path.with_suffix(".capture.json").read_bytes())
    expected = depth_report["capture"]["expected"]
    assert depth_report["qc"]["status"] == "Passed" and expected["audioBits"] == 32, depth_report
    streams = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-show_streams", "-of", "json", depth_path]))["streams"]
    assert [stream["codec_name"] for stream in streams] == ["v210", "pcm_s32le"], streams
    packed = subprocess.check_output(["ffmpeg", "-v", "error", "-i", depth_path, "-map", "0:v:0", "-c:v", "copy", "-f", "data", "-"])
    pcm32 = subprocess.check_output(["ffmpeg", "-v", "error", "-i", depth_path, "-map", "0:a:0", "-f", "s32le", "-"])
    count = expected["videoFrames"]
    assert count >= 5, ("recorded frames", count, depth_report)
    assert len(packed) == count * 1024, ("v210 bytes", len(packed), count * 1024)
    assert len(pcm32) == count * 1920 * 8, ("PCM bytes", len(pcm32), count * 1920 * 8)
    first = (int.from_bytes(pcm32[:4], "little") >> 16) * pow(257, -1, 65536) % 65536
    for n in range(count):
        assert packed[n * 1024:(n + 1) * 1024] == bytes([(first + n) & 255]) * 1024
        value = (((first + n) * 257 & 65535) << 16) | 123
        assert pcm32[n * 15360:(n + 1) * 15360] == value.to_bytes(4, "little") * 3840
    analog_path = Path(json.loads((case / "decklink-analog.json").read_bytes()))
    report = json.loads(analog_path.with_suffix(".capture.json").read_bytes())
    capture, qc = report["capture"], report["qc"]
    assert capture["videoSource"] == "Composite" and "RCA" in capture["audioSource"], capture
    assert qc["status"] == "Passed" and capture["validVideoFrames"] == qc["decoded"]["videoFrames"] >= 5, report
    assert capture["expected"]["audioSampleFrames"] == qc["decoded"]["audioSampleFrames"] == 1920 * capture["validVideoFrames"], report
    stops = json.loads((case / "decklink-stops.json").read_bytes())
    assert len(set(paths + list(stops.values()))) == 5
    for reason, name in stops.items():
        report = json.loads(Path(name).with_suffix(".capture.json").read_bytes())
        capture = report["capture"]
        assert capture["expected"]["videoFrames"] >= 5
        assert capture["expected"]["videoFrames"] == report["qc"]["decoded"]["videoFrames"]
        assert capture["expected"]["audioSampleFrames"] == report["qc"]["decoded"]["audioSampleFrames"]
        assert bool(capture.get("inputModeChanged")) == (reason == "switched")
        assert bool(capture.get("captureError")) == (reason == "failed")


def main(app, evidence, *, firewire_device=None, decklink_device=None):
    evidence.mkdir(parents=True, exist_ok=False)
    firewire = firewire_device is not None or os.environ.get("CAPTURERACK_WINDOW_FIREWIRE") == "1"
    runtime = app.parent
    if not (runtime / "Uno.UI.dll").is_file():
        runtime = runtime.parent / "Resources"
    assert (runtime / "Uno.UI.dll").is_file(), runtime
    with tempfile.TemporaryDirectory(dir=evidence.parent) as folder:
        hook = Path(folder) / "WindowCheck.dll"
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
        if decklink_device is not None:
            prefs = evidence / "settings.json"
            prefs.write_text(json.dumps({"LanguageOverride": "en"}))
            env = dict(os.environ, CAPTURERACK_UNO_PREFERENCES=str(prefs))
            for key in ("CAPTURERACK_WINDOW_DECKLINK", "CAPTURERACK_WINDOW_RESTORE"):
                env.pop(key, None)
            if sys.platform != "darwin":
                env["DOTNET_STARTUP_HOOKS"] = str(hook)
            else:
                env.pop("DOTNET_STARTUP_HOOKS", None)
            run_named_card(app, evidence, env, decklink_device)
            if not json.loads((evidence / "card.json").read_bytes())["paths"]:
                raise SystemExit(2)
            return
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
        preferences = {"LanguageOverride": os.environ.get("CAPTURERACK_CAPTURE_LANGUAGE", "en"), "Theme": "Dark"}
        if os.environ.get("CAPTURERACK_CAPTURE_LAYOUT") == "1":
            preferences["WorkspaceLayout"] = "Focus"
        (evidence / "settings.json").write_text(json.dumps(preferences), encoding="utf-8")
        subprocess.run([sys.executable, Path(__file__).resolve().parents[1] / "create_uno_qc_fixtures.py", evidence / "fixtures"], check=True)
        env = dict(os.environ, DOTNET_STARTUP_HOOKS=str(hook), CAPTURERACK_WINDOW_CHECK=str(evidence),
                   CAPTURERACK_UNO_PREFERENCES=str(evidence / "settings.json"),
                   CAPTURERACK_WINDOW_PRIOR_MOV=str(prior), CAPTURERACK_WINDOW_DIRECTORY_ALIAS=str(alias))
        if firewire_device is not None:
            env["CAPTURERACK_WINDOW_FIREWIRE"] = "1"
            env["CAPTURERACK_WINDOW_FIREWIRE_ID"] = firewire_device
        else:
            env.pop("CAPTURERACK_WINDOW_FIREWIRE_ID", None)
        if sys.platform == "darwin":
            env.pop("DOTNET_STARTUP_HOOKS")
            if not firewire and not os.environ.get("CAPTURERACK_CAPTURE_LAYOUT"):
                sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
                from rf_decode import exercise_decoded_file
                exercise_decoded_file(app, evidence / "playing-seek", Path(folder), env, seeks_only=True)
                from domesday.window import exercise_receiver
                ddd = evidence / "domesday"
                ddd.mkdir()
                exercise_receiver(app, ddd, Path(folder), env, fixture=True)
                case = evidence / "camera"
                case.mkdir()
                library = Path(folder) / "libfixture.dylib"
                fixture = Path(__file__).resolve().parents[1] / "mac/camera_fixture.c"
                subprocess.run(["cc", "-Wall", "-Wextra", "-Werror", "-dynamiclib", fixture, "-o", library], check=True)
                mpeg2_check = Path(__file__).with_name("camera_mpeg2.py")
                subprocess.run([sys.executable, mpeg2_check, "generate", case, "1280x720", "25"], check=True)
                jpeg = case / "first-frame.jpg"
                subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=s=1280x720",
                                "-frames:v", "1", str(jpeg)], check=True)
                prefs = case / "settings.json"
                prefs.write_text(json.dumps(preferences), encoding="utf-8")
                from speaker.verify_loopback import test_outputs
                with test_outputs(), (case / "window.log").open("wb") as log:
                    subprocess.run([app], env=dict(env, CAPTURERACK_WINDOW_CHECK=str(case),
                                   CAPTURERACK_WINDOW_AVCAMERA=str(library), CAPTURERACK_UNO_PREFERENCES=str(prefs),
                                   CAPTURERACK_TEST_JPEG=str(jpeg), CAPTURERACK_TEST_MPEG2=str(case / "frame.m2v")),
                                   stdout=log, stderr=subprocess.STDOUT, timeout=180, check=True)
                subprocess.run([sys.executable, mpeg2_check, "verify", case, "AVFoundation"], check=True)
                subprocess.run([sys.executable, fixture.with_name("verify_camera_clips.py"), case], check=True)
                saved = json.loads(prefs.read_bytes())
                assert saved["CaptureBackendId"] == "macos.avfoundation" and saved["Camera"]["AudioDeviceId"] == "mic-B", saved
                with (case / "cold-camera.log").open("wb") as log:
                    subprocess.run([app], env=dict(env, CAPTURERACK_WINDOW_CHECK=str(case), CAPTURERACK_CAMERA_RESTORE="1",
                                   CAPTURERACK_WINDOW_AVCAMERA=str(library), CAPTURERACK_UNO_PREFERENCES=str(prefs)),
                                   stdout=log, stderr=subprocess.STDOUT, timeout=120, check=True)
                if (error := case / "error.txt").exists():
                    raise AssertionError(error.read_text())
                restored = Path(json.loads((case / "restored-camera.json").read_bytes()))
                streams = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-show_streams", "-of", "json", restored]))["streams"]
                assert (streams[0]["width"], streams[0]["height"], streams[0]["r_frame_rate"], streams[1]["channels"]) == (1280, 720, "25/1", 2)
                assert json.loads((case / "camera-catalog.json").read_bytes()) == {"requests": 2, "cameras": 2}
        if not firewire and sys.platform in ("linux", "darwin") and not os.environ.get("CAPTURERACK_CAPTURE_LAYOUT"):
            check_decklink_window(app, evidence, env, Path(folder))
        if not firewire and not any(os.environ.get(key) for key in
                ("CAPTURERACK_CAPTURE_LAYOUT", "CAPTURERACK_SETTINGS_CHECK", "CAPTURERACK_CAMERA_DEVICE")):
            check_capture_restore(app, evidence, env)
            sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
            from verify_qc_close import verify_qc_close
            verify_qc_close(app, evidence / "close-qc", prior, env)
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
    if firewire:
        from verify_firewire import check_clips
        check_clips(evidence, uno=True, device=firewire_device)
        return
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
    closing_report, = (evidence / "closing-clip").glob("*.capture.json")
    closed = json.loads(closing_report.read_bytes())
    assert Path(closed["file"]).is_file() and closed["qc"]["status"] == "Passed", closed
    assert closed["qc"]["decoded"]["videoFrames"] == closed["capture"]["expected"]["videoFrames"] >= 5, closed
    checks = [check_clip(path, prores=index == 1) for index, path in enumerate(paths)]
    (evidence / "verified.json").write_text(json.dumps(checks, indent=2))
    print(checks)


if __name__ == "__main__":
    import argparse
    import re

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("app", type=Path)
    parser.add_argument("evidence", type=Path)
    devices = parser.add_mutually_exclusive_group()
    devices.add_argument("--decklink-device", metavar="NAME", help="verify consecutive clips on the card's routed inputs")
    devices.add_argument("--firewire-device", metavar="ieee1394:GUID",
                        help="record two clips from this playing Linux tape device through the desktop window")
    args = parser.parse_args()
    device = args.firewire_device
    if device is not None and (sys.platform != "linux" or not re.fullmatch(r"ieee1394:[0-9a-fA-F]{16}", device)):
        parser.error("--firewire-device requires Linux and the device ID ieee1394: followed by 16 hexadecimal digits")
    if args.decklink_device is not None and (sys.platform not in ("linux", "darwin") or not args.decklink_device.strip()):
        parser.error("--decklink-device requires a named Linux or macOS DeckLink device")
    main(args.app.resolve(), args.evidence.resolve(), firewire_device=device.lower() if device else None,
         decklink_device=args.decklink_device)
