"""Build and compare the real native studio windows from two independent source checkouts.

Usage: python verify.py BASELINE_CHECKOUT CANDIDATE_CHECKOUT EMPTY_EVIDENCE_DIRECTORY
Use disposable checkouts: each build uses the test entry point and an isolated settings file.
"""
import json
import os
from pathlib import Path
import subprocess
import sys


def exercise(checkout, output, background, *, locked_navigation=False, rf=False, card=None, firewire=False, media_device=None, media_baseline=False, media_rf_close=False, camera_report=False, create_camera_folder=False, movie_overrun=False, encoder_overrun=False, report_conflict=False):
    output.mkdir()
    firewire = firewire or os.environ.get('CAPTURERACK_WINDOW_FIREWIRE') == '1'
    if not rf and not card and not firewire and not media_device:
        subprocess.run([sys.executable, Path(__file__).resolve().parents[1] / "create_uno_qc_fixtures.py", output / "fixtures"], check=True)
    binary = output / "app"
    targets = Path(__file__).with_name("Fixture.targets").resolve()
    # Substitute the device read alone. Each revision still runs its own timer, selectors and presentation.
    source = (checkout / "src/UI/CaptureRack.App/MainWindow.xaml.cs").read_text(encoding="utf-8-sig")
    sdk_read = "DeckLinkCapture.GetLockedVideoInputMode"
    assert source.count(sdk_read) == 1, "Locate the native idle status reader"
    fixture_source = output / "MainWindow.xaml.cs"
    source = source.replace(sdk_read, "ReadFixtureDeckLinkMode")
    if not (card or rf or firewire or media_device):
        runner = "CreatePreviewRunner(feed, recorder, audioMonitor, Publish, stop.Token)"
        scan = "DeckLinkCapture.ScanVanc"
        assert source.count(runner) == source.count(scan) == 1, "Locate preview and ancillary hardware calls"
        source = source.replace(runner, "IsDeckLinkActive && deckLinkInspector.SelectedDevice?.PersistentId == IdleDeviceId "
                                       f"? FixtureRunner(deckLinkInspector.SelectedDevice!, Publish, stop.Token) : {runner}")
        source = source.replace(scan, "FixtureScan")
    fixture_source.write_text(source, encoding="utf-8")
    report_args = []
    if camera_report:
        # Observe the actual v1 export at the clipboard boundary without replacing the user's clipboard.
        report_source = (checkout / "src/UI/CaptureRack.App/Views/DirectShowCapabilitiesView.Diagnostics.cs").read_text(encoding="utf-8-sig")
        sink = "Details.CopyReport("
        assert report_source.count(sink) == 1
        source_path = output / "DirectShowCapabilitiesView.Diagnostics.cs"
        source_path.write_text(report_source.replace(sink, "CaptureReportForComparison("), encoding="utf-8")
        report_args.append(f"-p:StudioCameraReportSource={source_path}")
        graph_source = (checkout / "src/UI/CaptureRack.App/Views/DirectShowCapabilitiesView.Preview.cs").read_text(encoding="utf-8-sig")
        constructor = "new(DirectShowJpegDecoder.DecodeAsync)"
        assert graph_source.count(constructor) == 1
        graph_path = output / "DirectShowCapabilitiesView.Preview.cs"
        graph_path.write_text(graph_source.replace(constructor, "new(DirectShowJpegDecoder.DecodeAsync, RunEvidenceGraph)"), encoding="utf-8")
        report_args.append(f"-p:StudioCameraPreviewSource={graph_path}")
    subprocess.run(["dotnet", "publish", checkout / "src/UI/CaptureRack.App", "-c", "Release",
                    "-p:Platform=x64", "-r", "win-x64", "--self-contained", "-o", binary,
                    *report_args,
                    *(["-p:StudioCardCheck=true"] if card else []),
                    *(["-p:StudioMediaQcCheck=true"] if media_device else []),
                    f"-p:StudioWindowFixtureSource={fixture_source}", f"-p:CustomAfterMicrosoftCommonTargets={targets}"], check=True)
    if media_device and not media_device.startswith("simulate:"):
        subprocess.run(["dotnet", "publish", checkout / "src/CaptureRack.Probe", "-c", "Release",
                        "-p:Platform=x64", "-r", "win-x64", "--self-contained", "-o", output / "Probe"], check=True)
    env = dict(os.environ, CAPTURERACK_STUDIO_CHECK=str(output),
               CAPTURERACK_LOCKED_NAVIGATION="1" if locked_navigation else "0",
               CAPTURERACK_EXPECT_BACKGROUND="1" if background else "0",
               CAPTURERACK_RF_CLOCK_BASELINE="1" if output.name == "before" else "0",
               CAPTURERACK_STUDIO_RF="1" if rf else "0")
    if media_device:
        subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=s=96x64:r=25",
                        "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-t", "0.2", "-c:v", "mpeg4",
                        "-c:a", "pcm_s16le", output / "reference.mov"], check=True)
        env["CAPTURERACK_CHECK_CAMERA_DIRECTORY"] = "1" if create_camera_folder else "0"
        env["CAPTURERACK_WINDOW_MEDIA_QC"] = media_device
        env["CAPTURERACK_MEDIA_QC_BASELINE"] = "1" if media_baseline else "0"
        env["CAPTURERACK_MEDIA_QC_RF_CLOSE"] = "1" if media_rf_close else "0"
    env["CAPTURERACK_CHECK_REPORT_CONFLICT"] = "1" if report_conflict else "0"
    env["CAPTURERACK_CHECK_ENCODER_OVERRUN"] = "1" if encoder_overrun else "0"
    env["CAPTURERACK_CHECK_MOV_OVERRUN"] = "1" if movie_overrun else "0"
    if firewire:
        env["CAPTURERACK_WINDOW_FIREWIRE"] = "1"
    if card:
        env["CAPTURERACK_STUDIO_CARD"] = card
    else:
        env.pop("CAPTURERACK_STUDIO_CARD", None)
    subprocess.run([binary / "CaptureRack.App.exe"], env=env, timeout=180, check=True)
    if (error := output / "error.txt").exists():
        raise AssertionError(error.read_text(encoding="utf-8-sig"))
    if media_device:
        rows = json.loads((output / "published.json").read_bytes())
        assert len({row["Id"] for row in rows}) == len(rows) == (2 if media_baseline or media_rf_close else 3)
        for row in rows:
            path = Path(row["path"])
            assert path.parent == (output / "new camera folder" / "clips" if create_camera_folder else output)
            probe = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-count_frames", "-select_streams", "v:0",
                               "-show_entries", "stream=nb_read_frames", "-of", "json", path]))
            decoded = int(probe["streams"][0]["nb_read_frames"])
            assert decoded > 0
            if row["packets"] is not None:
                assert row["packets"] * (192 if media_device.endswith("192") else 188) == path.stat().st_size
            else:
                assert decoded == (row["dv"] if row["dv"] is not None else row["media"])
        return rows
    if env.get("CAPTURERACK_WINDOW_FIREWIRE") == "1":
        sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "uno_recording_window"))
        from verify_firewire import check_clips
        return check_clips(output)
    if card:
        result = json.loads((output / "card.json").read_bytes())
        if result["outcome"] == "close-requested":
            sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "uno_recording_window"))
            from verify_decklink import verify_card_clips
            result["recordedSignal"] = verify_card_clips(output, result, card, 3)
            result["outcome"] = "clips-and-close-verified"
        return result
    result = "settings-window.json" if os.environ.get("CAPTURERACK_SETTINGS_CHECK") == "1" else "rf-window.json" if rf else "window.json"
    if result == "window.json":
        bad = output / "bad-settings"
        subprocess.run([binary / "CaptureRack.App.exe"], env=dict(env, CAPTURERACK_STUDIO_CHECK=str(bad),
            CAPTURERACK_STUDIO_BAD_SETTINGS="1"), timeout=120, check=True)
        if (error := bad / "error.txt").exists():
            raise AssertionError(error.read_text(encoding="utf-8-sig"))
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
            # An attached NTSC test clip can start at any point in the fractional PCM cadence.
            frames = capture["expected"]["videoFrames"]
            assert capture["audioPackets"] == frames, path
            numerator = frames * 48000 * 1001
            assert numerator // 30000 <= capture["expected"]["audioSampleFrames"] <= (numerator + 29999) // 30000, path
            for metric in ("audioSampleFrames", "videoFrames"):
                assert capture["expected"][metric] == qc["decoded"][metric] > 0


if __name__ == "__main__":
    import argparse
    if sys.argv[1:2] == ["--media-qc"]:
        media = argparse.ArgumentParser(description="Check background recording QC and close on a named camera or simulated tape.")
        media.add_argument("--media-qc", required=True)
        mode = media.add_mutually_exclusive_group()
        mode.add_argument("--close-during-rf", action="store_true", help="switch to RF playback while both clip checks are pending before closing")
        mode.add_argument("--foreground-baseline", action="store_true", help="exercise two clips on the previous foreground-QC host")
        media.add_argument("--create-camera-folder", action="store_true", help="test a conflicting file, then record into a new nested camera directory")
        media.add_argument("checkout", type=Path)
        media.add_argument("evidence", type=Path)
        args = media.parse_args()
        if args.create_camera_folder and args.media_qc.startswith("simulate:"):
            media.error("--create-camera-folder requires a camera")
        print(exercise(args.checkout.resolve(), args.evidence.resolve(), True, media_device=args.media_qc, create_camera_folder=args.create_camera_folder,
                       media_baseline=args.foreground_baseline, media_rf_close=args.close_during_rf))
        sys.exit(0)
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
    parser.add_argument("--rtl-iq-fixture", type=Path, help="also record I/Q FLAC with the Windows RTL fixture and validate the candidate sidecar")
    clip_options = parser.add_mutually_exclusive_group()
    clip_options.add_argument("--compare-rf-clips", action="store_true", help="verify direct and consecutive I/Q FLAC, history and report actions in both revisions")
    clip_options.add_argument("--compare-rf-report-action", action="store_true", help="compare ordinary RTL report actions in two revisions with shared history")
    clip_options.add_argument("--compare-rf-history", action="store_true", help="check the native change from no ordinary RF history to one entry per clip")
    parser.add_argument("--firewire", action="store_true", help="compare native DV, TS188 and TS192 recording and preview")
    parser.add_argument("--encoding-restart", action="store_true", help="compare against a baseline that lost software settings in native mode")
    parser.add_argument("--camera-report", action="store_true", help="compare the exported DirectShow v1 diagnostic report")
    parser.add_argument("--baseline-locked-navigation", action="store_true", help="baseline disabled QC and settings while recording")
    parser.add_argument("--report-conflict", action="store_true", help="reserve the encoding report after remux and verify the retained media")
    parser.add_argument("--encoder-overrun", action="store_true", help="stall FFV1 and recover the accepted video and PCM before normal clips")
    parser.add_argument("--movie-overrun", action="store_true", help="stall the candidate MOV writer before the normal clip comparison")
    parser.add_argument("--baseline-background-qc", action="store_true", help="baseline already finalizes QC in the background")
    parser.add_argument("--uno-scopes", type=Path, help="compare native RF planes against a generated-CVBS Uno window run")
    args = parser.parse_args()
    if (args.movie_overrun or args.encoder_overrun or args.report_conflict) and (args.rf or args.firewire):
        parser.error("writer checks require the test signal")
    check_clips = args.compare_rf_clips or args.compare_rf_history or args.compare_rf_report_action
    if check_clips and not (args.rf and args.rtl_iq_fixture):
        parser.error("RF recording comparisons need --rf and --rtl-iq-fixture")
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
        sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "uno_recording_window"))
        from hifi_fixture import stereo_fixture
        audio = evidence / "stereo_RTL-1500000Hz_hifi_8.000msps.s16"
        stereo_fixture(audio)
        os.environ["CAPTURERACK_STUDIO_HIFI"] = str(audio)
        if args.rtl_iq_fixture:
            os.environ["CAPTURERACK_RTLSDR_LIBRARY"] = str(args.rtl_iq_fixture.resolve(strict=True))
            os.environ["CAPTURERACK_STUDIO_IQ_FIXTURE"] = "1"
        if args.compare_rf_clips:
            os.environ["CAPTURERACK_STUDIO_RAMP_HISTORY"] = "1"
        if check_clips:
            os.environ["CAPTURERACK_STUDIO_RF_HISTORY"] = "0" if args.compare_rf_history else "1"
            if not args.compare_rf_history:
                os.environ["CAPTURERACK_RF_REPORT_ACTION"] = "1" if args.compare_rf_clips else "0"
        os.environ.pop("CAPTURERACK_STUDIO_RF_CREATE_FOLDER", None)
        before = exercise(baseline, evidence / "before", True, rf=True)
        if args.compare_rf_clips:
            os.environ["CAPTURERACK_STUDIO_RF_CREATE_FOLDER"] = "1"
        if args.compare_rf_history:
            os.environ["CAPTURERACK_STUDIO_RF_HISTORY"] = "1"
        if args.compare_rf_report_action:
            os.environ["CAPTURERACK_RF_REPORT_ACTION"] = "1"
        after = exercise(candidate, evidence / "after", True, rf=True)
        if args.compare_rf_clips:
            assert json.loads((evidence / "after/ramp-details.json").read_bytes())["hasDetails"]
        statuses = json.loads((evidence / "after/rf-status.json").read_bytes())
        assert statuses == {
            "empty": "StudioNoRfFile/Informational", "opening": "StudioRfOpeningFile/Informational",
            "picker-1": "StudioRfPaused/Informational", "picker-2": "PreviewFailed/Error",
            "picker-3": "PreviewFailed/Error", "picker-4": "StudioRfPaused/Informational",
            "decode-failed": "PreviewFailed/Error", "decode-reset": "StudioRfPaused/Informational",
            "playing": "StudioRfPlaying/Success", "paused": "StudioRfPaused/Informational",
            "end": "StudioRfFileEnd/Informational", "replay": "StudioRfPlaying/Success",
        }, statuses
        assert json.loads((evidence / "after/rf-copy.json").read_bytes())["receiverOnly"]
        assert before == after, "Native RF geometry, playhead, ADC trace or FFT changed"
        assert (evidence / "before" / "rf-end-action.txt").read_text() in ("Play", "Replay")
        assert (evidence / "after" / "rf-end-action.txt").read_text() == "Replay"
        for name in ("rf-commands.json", "rf-slider.json", "rf-slider-keys.json", "rf-seek-scope.json", "rf-rate-picture.json", "rf-meter-window.json", "rf-tuning.json"):
            assert json.loads((evidence / "before" / name).read_bytes()) == json.loads((evidence / "after" / name).read_bytes()), name
        if args.rtl_iq_fixture:
            sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
            from verify_iq_flac import verify_iq_flac
            for revision in ("before", "after"):
                [clip] = (evidence / revision).glob("native_*_IQ_1.024msps.flac")
                verify_iq_flac(clip, fixture=True, require_report=args.compare_rf_clips or revision == "after")
                if check_clips:
                    clips = list((evidence / revision / "receiver").rglob("*_IQ_*.flac"))
                    assert len(clips) == 2
                    for clip in clips:
                        verify_iq_flac(clip, fixture=True)
        for standard in ("pal", "ntsc"):
            def scope(folder):
                return json.loads((evidence / folder / (standard + ".json")).read_bytes())
            assert scope("before") == scope("after"), standard + " paused field or Y/U/V waveform changed"
            if args.uno_scopes:
                uno = json.loads((args.uno_scopes / (standard + ".json")).read_bytes())
                assert {key: scope("after")[key] for key in ("anchor", "rows")} == uno, standard + " native/Uno field or Y/U/V waveform differs"
        print("Native RF geometry, paused field and waveform parity verified.")
        sys.exit(0)
    compare(exercise(baseline, evidence / "before", args.baseline_background_qc, camera_report=args.camera_report,
                     locked_navigation=args.baseline_locked_navigation),
            exercise(candidate, evidence / "after", True, camera_report=args.camera_report, movie_overrun=args.movie_overrun,
                     encoder_overrun=args.encoder_overrun, report_conflict=args.report_conflict))
    if args.report_conflict:
        folder = evidence / "after"
        case = json.loads((folder / "report-conflict.json").read_bytes())
        saved, target = Path(case["saved"]), Path(case["target"])
        assert saved.parent == target.parent == folder / "report-conflict"
        assert Path(str(saved) + ".encoding.json").read_text() == "prior report"
        checkpoint = json.loads(Path(str(target) + ".partial.mkv.checkpoint.json").read_bytes())
        assert checkpoint["videoFramesToEncoder"] > 0
        streams = json.loads(subprocess.check_output([
            "ffprobe", "-v", "error", "-count_frames", "-show_streams", "-of", "json", saved
        ]))["streams"]
        assert [s["codec_name"] for s in streams] == ["ffv1", "pcm_s16le"], streams
        assert int(streams[0]["nb_read_frames"]) == checkpoint["videoFramesToEncoder"]
        # Remuxing PCM may split each input packet. Compare decoded sample frames
        # against the exact 48 kHz generator clock at both ends of this clip.
        frames = json.loads(subprocess.check_output([
            "ffprobe", "-v", "error", "-select_streams", "a:0", "-show_entries", "frame=nb_samples", "-of", "json", saved
        ]))["frames"]
        first = case["firstTick"]
        end = first + checkpoint["audioPacketsToEncoder"]
        assert sum(f["nb_samples"] for f in frames) == (end * 48000 * 1001 // 30000 - first * 48000 * 1001 // 30000)
    if args.encoder_overrun:
        folder = evidence / "after"
        [checkpoint] = folder.glob("*.partial.mkv.checkpoint.json")
        state = json.loads(checkpoint.read_bytes())
        streams = json.loads(subprocess.check_output([
            "ffprobe", "-v", "error", "-count_frames", "-show_streams", "-of", "json", folder / "recovered-encoder.mkv"
        ]))["streams"]
        assert [(s["codec_name"], int(s["nb_read_frames"])) for s in streams] == [
            ("ffv1", state["videoFramesToEncoder"]), ("pcm_s16le", state["audioPacketsToEncoder"])
        ], streams
    old = json.loads((evidence / "before/chrome.json").read_bytes())
    new = json.loads((evidence / "after/chrome.json").read_bytes())
    assert len(old) == len(new) == 15
    for previous, current in zip(old, new):
        width = current["width"]
        assert current["brand"] == (width >= 620), current
        assert current["caption"] == (width >= 820), current
        assert current["storage"] == (width >= 760), current
        assert current["row"] == int(width < 1040), current
        assert current["gap"] >= (36 if current["caption"] else -1) and current["right"] >= current["inset"] - 1, current
        if width >= 620 or not previous["brand"]:
            assert current == previous, (previous, current)
        else:
            assert current["sourceLeft"] < previous["sourceLeft"]
            for key in ("width", "inset", "caption", "storage", "row", "sourceWidth"):
                assert current[key] == previous[key], (key, previous, current)
    if args.encoding_restart:
        for name in ("before", "after"):
            case = evidence / name / "encoding-restart"
            for phase in ("save", "load"):
                env = dict(os.environ, CAPTURERACK_STUDIO_CHECK=str(case), CAPTURERACK_ENCODING_RESTART=phase,
                           CAPTURERACK_LEGACY_ENCODING="1" if name == "before" else "0")
                subprocess.run([case.parent / "app/CaptureRack.App.exe"], env=env, check=True, timeout=90)
                if (error := case / "error.txt").exists():
                    raise AssertionError(error.read_text(encoding="utf-8-sig"))
                active = json.loads((case / (phase + ".json")).read_bytes())
                assert active["Output"] == (0 if phase == "save" else 1 if name == "before" else 2), active
                if phase == "save":
                    profile = json.loads((case / "settings.json").read_bytes())
                    assert profile["RecordingEncoding"]["Output"] == 0
                    assert ("CustomEncoding" in profile) == (name == "after")
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
    from verify_qc_close import verify_qc_close
    verify_qc_close(evidence / "after/app/CaptureRack.App.exe", evidence / "close-qc",
                    evidence / "after/fixtures/clean.mov", os.environ)
    for name in ("settings-window.json", "settings-matched.json", "settings-recovery.json", "instruments.json", "scope-rasters.json", "scope-labels.json", "instrument-captions.json", "interactions.json", "decklink-routing.json", "decklink-vanc.json", "decklink-edits.json", "decklink-restart.json", "decklink-idle.json", "decklink-notices.json", "unavailable-source.json", "storage-views.json", "bad-settings/read.json"):
        assert json.loads((evidence / "before" / name).read_bytes()) == json.loads((evidence / "after" / name).read_bytes()), name
    def camera_rows(side):
        return json.loads((evidence / side / "camera-formats.json").read_bytes())
    before_camera, after_camera = camera_rows("before"), camera_rows("after")
    # This measured row changed its unit from samples to packets. All other evidence stays comparable.
    for rows, units in ((before_camera, ("samples", "packets")), (after_camera, ("packets",))):
        [measured] = [row for row in rows if "Driver-reported drops" in row.get("samples", "")]
        assert measured["samples"] in (f"Video · 3 {unit}\nDriver-reported drops · 2" for unit in units)
        del measured["samples"]
    assert before_camera == after_camera, "Camera format selection, control geometry or other sample evidence changed"
    if args.camera_report:
        for side in ("before", "after"):
            formats = json.loads((evidence / side / "camera-availability.json").read_bytes())
            assert [f["encoding"] for f in formats] == ["YUY2", "MPG2", "ZZZZ"]
            assert [(f["preview"], f["record"], f["start"]) for f in formats] == [(True, True, True), (False, True, True), (False, False, False)]
            assert all(f["sample"] and f["negotiate"] for f in formats)
            assert formats[0]["hint"] is None
            assert formats[2]["hint"] == "Live preview is unavailable for this format. You can still test sample delivery."
            record_only = "Recording is available. No picture preview."
            assert formats[1]["hint"] == record_only or (side == "before" and formats[1]["hint"] is None)
            live = json.loads((evidence / side / "camera-live-panel.json").read_bytes())
            old = live["manual"]["actual"]
            assert old == live["manual"]["expected"], (side, old, live["manual"]["expected"])
            if side == "after":
                assert "37 packets" in old[1] and "4 PCM frames" in old[1]
            assert old != live["opening"]["expected"]
            follows_live = live["opening"]["actual"] != old
            assert side != "after" or follows_live
            for stage in ("opening", "negotiated", "firstVideo", "firstAudio", "later"):
                assert live[stage]["actual"] == (live[stage]["expected"] if follows_live else old), (side, stage, live[stage])
            stopped = live["stopped"]["actual"]
            if side == "after":
                assert stopped == live["later"]["expected"], (side, stopped)
                for key in ("redrawn", "shortThenValid", "empty", "manualAgain", "reset"):
                    assert live[key]["actual"] == live[key]["expected"], (side, key, live[key])
            else:
                assert stopped in (live["stopped"]["expected"], live["later"]["expected"]), (side, stopped)
        names = json.loads((evidence / "after" / "camera-names.json").read_bytes())
        assert names == json.loads((evidence / "before" / "camera-names.json").read_bytes())
        assert names["firstAudio/Ffv1/Flac8"] == "Tape_01_CaptureRack_YYYYMMDD_HHmmss_DirectShow_Encoded_FFV1_FLAC8.mov (.mov / .mp4 / .mkv)"
        assert "_fff_DirectShow_" in names["negotiated/Native/Pcm"]
        assert "_16bit-PCM." in names["negotiated/Native/Pcm"]
        metrics = json.loads((evidence / "after" / "camera-metrics.json").read_bytes())
        assert metrics == json.loads((evidence / "before" / "camera-metrics.json").read_bytes())
        for stage, count in (("idle", None), ("opening", None), ("negotiated", "0"), ("firstVideo", "1"),
                             ("firstAudio", "1"), ("later", "2"), ("stopped", None)):
            values = [(m["Id"], m["Value"]) for m in metrics[stage]]
            assert values == [("ds-received", count or "—"), ("ds-decoded", count or "—"),
                              ("ds-skipped", "3" if count else "—"), ("ds-record-rejected", "—")], (stage, values)

        def manual_report(side):
            return json.loads((evidence / side / "camera-manual.json").read_bytes())
        before_manual, after_manual = manual_report("before"), manual_report("after")
        first_video = {"Bytes": 691200, "Start": "00:00:00.0010000", "End": "00:00:00.0410000", "Discontinuity": False}
        first_audio = {"Bytes": 16, "Frames": 4, "Start": "00:00:00.0060000", "End": "00:00:00.0070000", "Discontinuity": False}
        for name, expected_packet in (("FirstVideoPacket", first_video), ("FirstAudioPacket", first_audio)):
            assert after_manual.pop(name) == expected_packet, name
            if name in before_manual:
                assert before_manual.pop(name) == expected_packet, name
        assert before_manual == after_manual, "Existing manual DirectShow v1 report evidence changed"
        def pcm_report(side):
            return json.loads((evidence / side / "camera-pcm.json").read_bytes())
        before, after = pcm_report("before"), pcm_report("after")
        expected = {"Bytes": 16, "Frames": 2, "Start": "00:00:00.0060000", "End": "00:00:00.0070000", "Discontinuity": True}
        first_video = {"Bytes": 1, "Start": "00:00:00.0110000", "End": "00:00:00.0510000", "Discontinuity": True}
        for key in ("videoOnly", "negotiated", "first"):
            assert "FirstVideoPacket" not in after[key], key
        for key in ("firstVideo", "later", "stopped"):
            assert after[key].pop("FirstVideoPacket") == first_video, key
            if "FirstVideoPacket" in before[key]:
                assert before[key].pop("FirstVideoPacket") == first_video, key
        for key in ("first", "firstVideo", "later", "stopped"):
            assert after[key].pop("FirstAudioSample") == expected, key
            if "FirstAudioSample" in before[key]:
                assert before[key].pop("FirstAudioSample") == expected, key
        for key in ("videoOnly", "negotiated"):
            assert "FirstAudioSample" not in after[key], key
        assert before == after, "Existing native report fields changed"
    def profiles(folder):
        return json.loads((evidence / folder / "profiles.json").read_bytes())
    def configuration(folder):
        return json.loads((evidence / folder / "configuration.json").read_bytes())
    assert configuration("before") == configuration("after"), "Native appearance or QC results changed"
    assert profiles("before") == profiles("after"), "Native recording profiles changed"
    print("Native recording profiles, studio geometry, commands and two recordings verified.")
