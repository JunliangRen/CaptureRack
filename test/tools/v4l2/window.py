"""Run the Linux Uno camera inspector against real /dev and two isolated V4L2 catalogs."""
import hashlib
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


def verify_encoded_close(case):
    report_path, = case.glob("*.encoding.json")
    report = json.loads(report_path.read_bytes())
    path = Path(str(report_path).removesuffix(".encoding.json"))
    streams = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-show_streams",
                         "-of", "json", str(path)]))["streams"]
    assert [s["codec_name"] for s in streams] == ["ffv1"], streams
    digest = subprocess.check_output(["ffmpeg", "-nostdin", "-v", "error", "-i", str(path),
        "-pix_fmt", "yuyv422", "-threads", "1", "-fps_mode", "passthrough", "-f", "framehash", "-hash", "sha256", "-"], text=True)
    expected = {hashlib.sha256(bytes((16 + i, 128)) * (720 * 480)).hexdigest(): i for i in range(200)}
    frames = [expected[line.rsplit(",", 1)[1].strip()] for line in digest.splitlines() if not line.startswith("#")]
    assert all(b == (a + 1) % 200 for a, b in zip(frames, frames[1:]))
    assert len(frames) == report["captureVideoPackets"] == report["videoPacketsToEncoder"] >= 12
    assert not report["queueRejectedVideoPackets"] and not report["audioPacketsToEncoder"]
    print(path.name, len(frames), "verified FFV1 frames after closing the window", flush=True)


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
            cc = ["cc", "-std=gnu11", "-Wall", "-Wextra", "-Werror", "-fPIC"]
            subprocess.run([*cc, "-Dopen=stream_open", "-Dioctl=stream_ioctl", "-c", tools / "v4l2/stream.c",
                            "-o", case / "stream.o"], check=True)
            subprocess.run([*cc, "-shared", tools / "v4l2/catalog.c", case / "stream.o", "-o", case / "catalog.so"], check=True)
            subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720",
                            "-frames:v", "1", "-threads", "1", str(case / "frame.jpg")], check=True)
        env = dict(os.environ, DOTNET_STARTUP_HOOKS=str(hook),
                   CAPTURERACK_TEST_JPEG=str(case / "frame.jpg"), CAPTURERACK_WINDOW_V4L2=mode, CAPTURERACK_WINDOW_CHECK=str(case),
                   CAPTURERACK_UNO_PREFERENCES=str(case / "settings.json"))
        cmd = [str(app)]
        if mode != "real":
            nodes = case / "dev"
            nodes.mkdir()
            if mode == "fixture":
                for name in ("video197", "video198", "video199"):
                    (nodes / name).touch()
        with (case / "window.log").open("wb") as log:
            wm = subprocess.Popen(["openbox"], stdout=log, stderr=log) if mode == "fixture" else None
            try:
                completed = subprocess.run(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, timeout=120)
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
            verify_clips(case)
            verify_encoded_close(case)
        print(result, flush=True)


if __name__ == "__main__":
    main(*(Path(arg).resolve() for arg in sys.argv[1:]))
