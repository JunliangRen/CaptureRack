"""Generate a camera access unit and check recorded clips against the source bytes."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys


def generate(case, size, rate):
    subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i", f"testsrc2=size={size}:rate={rate}",
                    "-frames:v", "1", "-threads", "1", "-c:v", "mpeg2video", "-f", "mpeg2video", case / "frame.m2v"], check=True)


def verify(case, backend):
    reference = (case / "frame.m2v").read_bytes()
    expected = "SHA256:" + hashlib.sha256(reference).hexdigest()
    clips = json.loads((case / "mpeg2-clips.json").read_bytes())
    assert len(clips) == len(set(clips)) == 3
    for name in clips[:2]:
        path = Path(name)
        assert path.suffix == ".mp4", path
        report = json.loads(Path(name + ".recording.json").read_bytes())
        log = json.loads(path.with_suffix(".capture.json").read_bytes())
        assert report["captureBackend"] == log["nativeRecording"]["captureBackend"] == backend
        assert log["verificationBasis"] == f"{backend} recording report and full decode"
        qc = log["qc"]
        packets = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-select_streams", "v:0",
            "-show_packets", "-show_entries", "packet=data_hash", "-show_data_hash", "sha256", "-of", "json", name]))["packets"]
        counts = report["videoCounts"]
        assert report["error"] is None and report["video"]["encoding"] == "MPEG2" and not report["writerRejectedPackets"]
        assert counts["receivedPackets"] == counts["writtenPackets"] == qc["decoded"]["videoFrames"] == len(packets) >= 8
        assert not qc["problems"] and all(p["data_hash"].lower() == expected.lower() for p in packets)
        print(path.name, len(packets), "MPEG-2 packets matched the source", flush=True)

    encoded = Path(clips[2])
    qc = json.loads(encoded.with_suffix(".capture.json").read_bytes())["qc"]
    report = json.loads(Path(str(encoded) + ".encoding.json").read_bytes())
    assert qc["decoded"]["videoFrames"] == report["videoPacketsToEncoder"] == report["captureVideoPackets"] >= 8
    assert not qc["problems"] and not report["queueRejectedVideoPackets"]
    def frames(source):
        data = subprocess.check_output(["ffmpeg", "-v", "error", "-i", source, "-map", "0:v:0", "-pix_fmt", "yuv420p",
                                       "-threads", "1", "-fps_mode", "passthrough", "-f", "framemd5", "-"], text=True)
        return [line.split(",")[-1].strip() for line in data.splitlines() if line and not line.startswith("#")]
    assert frames(encoded) == frames(case / "frame.m2v") * qc["decoded"]["videoFrames"]
    print(encoded.name, qc["decoded"]["videoFrames"], "FFV1 pictures matched the MPEG-2 source", flush=True)


if __name__ == "__main__":
    case = Path(sys.argv[2])
    if sys.argv[1] == "generate":
        generate(case, *sys.argv[3:])
    elif sys.argv[1] == "verify":
        verify(case, sys.argv[3])
    else:
        raise ValueError(sys.argv[1])
