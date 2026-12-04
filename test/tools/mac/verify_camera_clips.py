"""Verify the frames saved by the macOS camera window fixture and each clip's own QC."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys


def verify(folder):
    clips = [folder / Path(name).name for name in json.loads((folder / "clips.json").read_bytes())]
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
        assert not report["writerRejectedPackets"] and not report["error"] and report["audio"] is None
        print(path.name, len(indices), "verified packets, driver drops:", drops, flush=True)


if __name__ == "__main__":
    verify(Path(sys.argv[1]))
