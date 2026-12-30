"""Run the Linux Uno camera inspector against real /dev and two isolated V4L2 catalogs."""
import array
import contextlib
import hashlib
import math
import json
import os
from pathlib import Path
import subprocess
import sys


def verify_clips(case):
    paths = [Path(p) for p in json.loads((case / "clips.json").read_bytes())]
    assert len(set(paths)) == len(paths) == 4
    jpeg = hashlib.sha256((case / "frame.jpg").read_bytes()).hexdigest()
    # The simulated YUYV source increments luma once per captured frame, with neutral chroma.
    yuyv = {hashlib.sha256(bytes((16 + index, 128)) * (720 * 480)).hexdigest(): index for index in range(200)}
    for index, path in enumerate(paths):
        report = json.loads(Path(str(path) + ".recording.json").read_bytes())
        qc = json.loads(path.with_suffix(".capture.json").read_bytes())["qc"]
        packets = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-select_streams", "v:0",
            "-show_packets", "-show_entries", "packet=data_hash", "-show_data_hash", "sha256", "-of", "json", str(path)]))["packets"]
        hashes = [packet["data_hash"].split(":")[1].lower() for packet in packets]
        count = report["videoCounts"]
        assert report["error"] is None and report["audio"] is None and not report["writerRejectedPackets"]
        assert len(hashes) == count["writtenPackets"] == count["receivedPackets"] == qc["decoded"]["videoFrames"] > 0
        assert not qc["problems"] and not count["discontinuities"]
        if index < 2:
            assert report["video"]["encoding"] == "MJPG" and set(hashes) == {jpeg}
        else:
            assert report["video"]["encoding"] == "YUY2"
            frames = [yuyv[h] for h in hashes]
            assert all(b == (a + 1) % 200 for a, b in zip(frames, frames[1:]))
        print(path.name, len(hashes), "verified packets", flush=True)


def verify_raw_formats(case):
    paths = json.loads((case / "format-clips.json").read_bytes())
    assert len(set(paths)) == len(paths) == 16
    width, height = 720, 480
    chroma = b"".join(bytes(v for x in range(0, width, 2) for v in (80 + y % 16, 170 + x % 16))
                      for y in range(height // 2))
    formats = (("nv12", "tv", 3), ("nv12", "tv", 0), ("nv12", "pc", 0),
               ("nv12", "pc", 2), ("uyvy422", None, 0), ("uyvy422", None, 0),
               ("yuv420p", "tv", 0), ("yuv420p", "tv", 0), ("yuv420p", "pc", 0), ("yuv420p", "pc", 0),
               ("gray", None, 0), ("gray", None, 0), ("gray16be", None, 0), ("gray16be", None, 0),
               ("uyvy422", None, 0), ("uyvy422", None, 0))
    for i, (path, (pixels, expected_range, gaps)) in enumerate(zip(map(Path, paths), formats, strict=True)):
        stream, = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-show_streams",
                              "-of", "json", path]))["streams"]
        assert stream["codec_name"] == ("ffv1" if i % 2 else "rawvideo"), stream
        filters = []
        if expected_range:
            filters = ["-vf", f"scale=in_range={expected_range}:out_range={expected_range}"]
            assert stream["color_range"] == expected_range, stream
        raw = subprocess.check_output(["ffmpeg", "-v", "error", "-i", path, "-map", "0:v:0", "-pix_fmt", pixels,
            *filters, "-threads:v", "1",
            "-fps_mode", "passthrough", "-f", "rawvideo", "-"])
        if pixels in ("uyvy422", "gray16be"):
            length = width * height * 2
        elif pixels == "gray":
            length = width * height
        else:
            length = width * height * 3 // 2
        assert len(raw) % length == 0
        count = len(raw) // length
        qc = json.loads(path.with_suffix(".capture.json").read_bytes())["qc"]
        assert qc["decoded"]["videoFrames"] == count >= 6 and not qc["problems"]
        report = json.loads(Path(str(path) + (".encoding.json" if i % 2 else ".recording.json")).read_bytes())
        connector = report["inputConnector"] if i % 2 else report["video"]["inputConnector"]
        assert connector == {"index": 1, "name": "S-Video"}, connector
        sequence = report["inputVideoSequence"]
        assert sequence == {"numberedFrames": count, "comparableIntervals": count - 1,
                            "missingFrames": gaps, "repeatedNumbers": 0, "backwardJumps": 0}, sequence
        assert report["driverDroppedVideoFrames"] is None
        assert report["queueRejectedVideoPackets" if i % 2 else "writerRejectedPackets"] == 0
        print(path.name, sequence["missingFrames"], "missing input sequence numbers", flush=True)
        if pixels.startswith("gray"):
            first = raw[0]
            low = bytes(x % 256 for x in range(width)) * height
            for n in range(count):
                high = b"".join(bytes([(first + n + y) % 200]) * width for y in range(height))
                frame = raw[n * length:(n + 1) * length]
                if pixels == "gray16be":
                    assert frame[::2] == high and frame[1::2] == low, (path, n)
                else:
                    assert frame == high, (path, n)
            print(path.name, stream["codec_name"], count, pixels, "frames matched every sample", flush=True)
            continue
        if pixels == "uyvy422":
            # Distinct Y0, Y1, U and V values expose misplaced rows and component swaps.
            first = raw[1] - 16
            block = bytearray(length)
            for y in range(height):
                group = bytes(v for x in range(0, 16, 2) for v in (80 + y % 16, 0, 160 + x % 16, 220 - y % 32))
                block[y * width * 2:(y + 1) * width * 2] = group * (width // 16)
            for n in range(count):
                block[1::4] = bytes([16 + (first + n) % 200]) * (length // 4)
                assert raw[n * length:(n + 1) * length] == block, (path, n)
            print(path.name, stream["codec_name"], count, "UYVY frames matched all components", flush=True)
            continue
        first = raw[0] - 16
        expected_chroma = chroma[::2] + chroma[1::2] if pixels == "yuv420p" else chroma
        for n in range(count):
            luma = b"".join(bytes([16 + (first + n + y) % 200]) * width for y in range(height))
            assert raw[n * length:(n + 1) * length] == luma + expected_chroma, (path, n)
        print(path.name, stream["codec_name"], expected_range, count, "frames matched Y and UV", flush=True)


def verify_pcm(path, video_codec):
    streams = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-show_streams",
                         "-of", "json", str(path)]))["streams"]
    assert streams[0]["codec_name"] == video_codec and streams[1]["codec_name"] == "pcm_s16le", streams
    assert streams[1]["channels"] == 2 and streams[1]["sample_rate"] == "48000"
    audio = array.array("h", subprocess.check_output(["ffmpeg", "-v", "error", "-i", str(path),
                        "-map", "0:a:0", "-f", "s16le", "-"]))
    # Count crossings on the loud part of each recovered channel; silence or a swapped pair fails.
    for samples, hz in zip((audio[::2], audio[1::2]), (440, 660)):
        active = [i for i, value in enumerate(samples) if abs(value) > 1000]
        assert active and active[-1] - active[0] > 4800
        start, end = active[0], active[-1]
        crossings = sum(samples[i] <= 0 < samples[i + 1] for i in range(start, end))
        assert abs(crossings * 48000 / (end - start) - hz) < 12, (hz, crossings, end - start)
    return len(audio) // 2


def verify_pcm_clips(case):
    paths = [Path(p) for p in json.loads((case / "pcm-clips.json").read_bytes())]
    assert len(set(paths)) == len(paths) == 2
    partial, = case.glob("*.partial.recording.json")
    interrupted = json.loads(partial.read_bytes())
    assert interrupted["error"] and interrupted["pcmSampleFrames"] > 0 and interrupted["videoCounts"]["writtenPackets"] > 0
    assert (case / interrupted["fileName"]).is_file()
    for path in paths:
        report = json.loads(Path(str(path) + ".recording.json").read_bytes())
        qc = json.loads(path.with_suffix(".capture.json").read_bytes())["qc"]
        samples = verify_pcm(path, "rawvideo")
        assert samples == qc["decoded"]["audioSampleFrames"] == report["pcmSampleFrames"] == report["audioCounts"]["writtenBytes"] // 4
        assert report["audioCounts"]["writtenPackets"] == report["audioCounts"]["receivedPackets"] > 0
        assert report["videoCounts"]["writtenPackets"] == qc["decoded"]["videoFrames"] >= 12
        assert report["error"] is None and not qc["problems"] and not report["writerRejectedPackets"]
        print(path.name, samples, "verified stereo samples", flush=True)


def verify_encoded_close(case):
    restored = case / "restored-camera.json"
    others = {str(p) + ".encoding.json" for p in json.loads((case / "format-clips.json").read_bytes())}
    if restored.is_file():
        others.add(json.loads(restored.read_bytes()) + ".encoding.json")
    report_path, = (p for p in case.glob("*.encoding.json") if str(p) not in others)
    report = json.loads(report_path.read_bytes())
    path = Path(str(report_path).removesuffix(".encoding.json"))
    verify_pcm(path, "ffv1")
    digest = subprocess.check_output(["ffmpeg", "-nostdin", "-v", "error", "-i", str(path),
        "-map", "0:v:0", "-pix_fmt", "yuyv422", "-threads", "1", "-fps_mode", "passthrough", "-f", "framehash", "-hash", "sha256", "-"], text=True)
    expected = {hashlib.sha256(bytes((16 + i, 128)) * (720 * 480)).hexdigest(): i for i in range(200)}
    frames = [expected[line.rsplit(",", 1)[1].strip()] for line in digest.splitlines() if not line.startswith("#")]
    assert all(b == (a + 1) % 200 for a, b in zip(frames, frames[1:]))
    assert len(frames) == report["captureVideoPackets"] == report["videoPacketsToEncoder"] >= 12
    assert not report["queueRejectedVideoPackets"] and report["audioPacketsToEncoder"] > 0
    print(path.name, len(frames), "verified FFV1 frames after closing the window", flush=True)


def main(app, evidence, hook=None):
    evidence.mkdir(parents=True, exist_ok=False)
    tools = Path(__file__).resolve().parents[1]
    if os.environ.get("CAPTURERACK_TEST_DUAL_DISPLAY") == "1":
        subprocess.run([sys.executable, tools / "uno_recording_window/dual_display.py"], check=True)
    if hook is None:
        hook_dir = evidence / "hook"
        hook = hook_dir / "WindowCheck.dll"
        subprocess.run(["dotnet", "build", tools / "uno_recording_window/WindowCheck.csproj", "-c", "Release",
                    "-o", hook_dir, f"-p:UnoRuntimeDirectory={app.parent}"], check=True)
    for mode in ("real", "empty", "fixture"):
        case = evidence / mode
        case.mkdir()
        if mode == "fixture":
            cc = ["cc", "-std=gnu11", "-Wall", "-Wextra", "-Werror", "-fPIC"]
            subprocess.run([*cc, "-Dopen=stream_open", "-Dioctl=stream_ioctl", "-c", tools / "v4l2/stream.c",
                            "-o", case / "stream.o"], check=True)
            subprocess.run([*cc, "-shared", tools / "v4l2/catalog.c", case / "stream.o", "-o", case / "catalog.so"], check=True)
            subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720",
                            "-frames:v", "1", "-threads", "1", str(case / "frame.jpg")], check=True)
            subprocess.run([sys.executable, tools / "uno_recording_window/camera_mpeg2.py", "generate", case, "720x480", "30000/1001"], check=True)
        env = dict(os.environ, DOTNET_STARTUP_HOOKS=str(hook), CAPTURERACK_TEST_MPEG2=str(case / "frame.m2v"),
                   CAPTURERACK_TEST_JPEG=str(case / "frame.jpg"), CAPTURERACK_WINDOW_V4L2=mode, CAPTURERACK_WINDOW_CHECK=str(case),
                   CAPTURERACK_UNO_PREFERENCES=str(case / "settings.json"))
        cmd = [str(app)]
        if mode != "real":
            nodes = case / "dev"
            nodes.mkdir()
            if mode == "fixture":
                for name in ("video197", "video198", "video199"):
                    (nodes / name).touch()
        with contextlib.ExitStack() as stack, (case / "window.log").open("wb") as log:
            if mode == "fixture":
                sys.path.insert(0, str(tools / "speaker"))
                from verify_loopback import add_sink, test_outputs
                stack.enter_context(test_outputs())
                env["PULSE_SERVER"] = os.environ["PULSE_SERVER"]
                env["CAPTURERACK_TEST_INPUT_MODULE"] = add_sink("CaptureRackUnplug")
                tone = case / "tone.raw"
                cycle = array.array("h", (int(8192 * math.sin(2 * math.pi * hz * i / 48000))
                    for i in range(48000) for hz in (440, 660)))
                tone.write_bytes(cycle.tobytes() * 120)
                player = subprocess.Popen(["paplay", "-d", "CaptureRackB", "--raw", "--format=s16le",
                                          "--channels=2", "--rate=48000", str(tone)], env=env)
                stack.callback(player.wait, 5)
                stack.callback(player.terminate)
            wm = subprocess.Popen(["openbox"], stdout=log, stderr=log) if mode == "fixture" else None
            try:
                completed = subprocess.run(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, timeout=120)
                if mode == "fixture" and completed.returncode == 0 and not (case / "error.txt").exists():
                    saved = json.loads((case / "settings.json").read_bytes())
                    assert saved["Camera"]["AudioDeviceId"] == "CaptureRackB.monitor" and saved["Camera"]["VideoInputIndex"] == 1, saved
                    assert saved["CaptureBackendId"] == "linux.v4l2", saved
                    completed = subprocess.run(cmd, env=dict(env, CAPTURERACK_WINDOW_V4L2="restore"),
                                               stdout=log, stderr=subprocess.STDOUT, timeout=90)
            finally:
                if wm:
                    wm.terminate()
                    wm.wait(timeout=5)
        if completed.returncode:
            raise AssertionError((case / "window.log").read_text(errors="replace")[-4000:])
        if (case / "error.txt").exists():
            raise AssertionError((case / "error.txt").read_text())
        result = json.loads((case / "v4l2-window.json").read_bytes())
        assert result["mode"] == mode and (mode == "real" or result["count"] == int(mode == "fixture")), result
        if mode == "fixture":
            subprocess.run([sys.executable, tools / "uno_recording_window/camera_mpeg2.py", "verify", case, "V4L2"], check=True)
            verify_clips(case)
            verify_raw_formats(case)
            verify_pcm_clips(case)
            verify_encoded_close(case)
            restored = Path(json.loads((case / "restored-camera.json").read_bytes()))
            verify_pcm(restored, "ffv1")
        print(result, flush=True)


if __name__ == "__main__":
    main(*(Path(arg).resolve() for arg in sys.argv[1:]))
