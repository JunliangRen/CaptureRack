"""Verify the frames saved by the macOS camera window fixture and each clip's own QC."""
import array
import hashlib
import json
from pathlib import Path
import subprocess
import sys


def verify(folder, with_audio):
    manifest = "pcm-clips.json" if with_audio else "clips.json"
    clips = [folder / Path(name).name for name in json.loads((folder / manifest).read_bytes())]
    assert len(set(clips)) == len(clips) == 2
    frames = {hashlib.sha256(bytes((128, 16 + i)) * (1280 * 720)).hexdigest(): i for i in range(200)}
    for path, drops in zip(clips, (1, 0)):
        report = json.loads(Path(str(path) + ".recording.json").read_bytes())
        qc = json.loads(path.with_suffix(".capture.json").read_bytes())["qc"]
        packets = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-select_streams", "v:0",
                            "-show_packets", "-show_entries", "packet=data_hash,pts_time", "-show_data_hash",
                            "sha256", "-of", "json", path]))["packets"]
        indices = [frames[p["data_hash"].split(":")[1].lower()] for p in packets]
        deltas = [(b - a) % 200 for a, b in zip(indices, indices[1:])]
        assert all(d in (1, 2) for d in deltas) and deltas.count(2) == drops, deltas
        times = [float(p["pts_time"]) for p in packets]
        assert all(abs((b - a) - d / 25) < 0.0011 for a, b, d in zip(times, times[1:], deltas))
        counts = report["videoCounts"]
        assert len(indices) == counts["receivedPackets"] == counts["writtenPackets"] == qc["decoded"]["videoFrames"] >= 6
        assert counts["discontinuities"] == report["driverDroppedVideoFrames"] == drops
        assert not report["writerRejectedPackets"] and not report["error"]
        if with_audio:
            pcm = report["audio"]
            assert (pcm["channels"], pcm["sampleRate"], pcm["bitsPerSample"]) == (2, 48000, 16)
            audio = subprocess.check_output(["ffmpeg", "-v", "error", "-i", path, "-map", "0:a:0", "-f", "s16le", "-"])
            pattern = array.array("h", (value for i in range(1920) for value in (i - 960, 8192 - i))).tobytes()
            packets = report["audioCounts"]["writtenPackets"]
            assert packets == report["audioCounts"]["receivedPackets"] > 0
            assert audio == pattern * packets
            assert len(audio) // 4 == qc["decoded"]["audioSampleFrames"] == report["pcmSampleFrames"]
            timing = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-select_streams", "a:0",
                "-show_packets", "-show_entries", "packet=pts_time", "-of", "json", path]))["packets"]
            offset = float(timing[0]["pts_time"]) - times[0]
            assert abs((offset - .01) - round((offset - .01) * 25) / 25) < .002, offset
        else:
            assert report["audio"] is None
        print(path.name, len(indices), "verified packets, driver drops:", drops, flush=True)


if __name__ == "__main__":
    folder = Path(sys.argv[1])
    verify(folder, False)
    verify(folder, True)
    partial, = folder.glob("*.partial.recording.json")
    interrupted = json.loads(partial.read_bytes())
    assert "disconnected" in interrupted["error"] and interrupted["pcmSampleFrames"] > 0
    assert interrupted["videoCounts"]["writtenPackets"] > 0 and (folder / interrupted["fileName"]).is_file()
