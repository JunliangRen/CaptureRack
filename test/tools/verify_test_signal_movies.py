"""Compare deterministic test recordings with the packets written by native WinUI at c4c754e."""

import argparse
import hashlib
import json
from pathlib import Path
import subprocess


# The input is the unmodified Windows test signal, warmed up at index 0 and recorded at 1..80.
# Hash one CSV row per demuxed packet in file order: stream, PTS, DTS, duration, size and payload SHA-256.
PACKETS = {
    "multichannel": "fd49de97a99b06944346775d1acea2a16d291317d7e11f63defbb1d1ba2e69f1",
    "normal": "ff939ff383be5e88044a0cb403438c7317e17e775caf0c218338ea706be1bcbe",
    "timing-faults": "6a3ff45cfab9a761313ac3746dc832255120e752069a03ebb95cd6626a7462b9",
}


def inspect_clip(movie):
    report = json.loads(movie.with_suffix(".capture.json").read_text(encoding="utf-8-sig"))
    capture, qc = report["capture"], report["qc"]
    assert qc["status"] == "Passed" and not qc["problems"], (movie, qc["problems"])
    expected = capture["expected"]
    decoded = qc["decoded"]
    assert expected["videoFrames"] == decoded["videoFrames"] > 0, movie
    assert expected["audioSampleFrames"] == decoded["audioSampleFrames"] > 0, movie
    assert (expected["fieldOrder"], expected["videoTag"], expected["audioBits"]) == ("bt", "v210", 16)
    assert Path(report["file"]).name == movie.name
    assert movie.stat().st_size == report["fileBytes"]
    return dict(video=decoded["videoFrames"], audio=decoded["audioSampleFrames"], channels=expected["audioChannels"],
                no_input=capture["noInputFrames"], missing=capture["missingVideoFrames"],
                audio_resets=capture["timing"]["audioTimestampResets"], report=movie.with_suffix(".capture.json").name)


def compare(folder):
    result = {}
    for name, digest in PACKETS.items():
        movie = folder / (name + ".mov")
        counts = inspect_clip(movie)
        rows = subprocess.check_output([
            "ffprobe", "-v", "error", "-show_packets", "-show_data_hash", "SHA256", "-show_entries",
            "packet=stream_index,pts,dts,duration,size,data_hash", "-of", "csv=p=0", movie
        ]).splitlines()
        actual = hashlib.sha256(b"\n".join(rows) + b"\n").hexdigest()
        if actual != digest:
            raise ValueError(f"{movie.name}: packet/timestamp SHA-256 {actual}, expected {digest}")
        faults = name == "timing-faults"
        assert (counts["video"], counts["audio"], counts["channels"]) == (79 if faults else 80, 128128, 8 if name == "multichannel" else 2), counts
        assert (counts["missing"], counts["no_input"], counts["audio_resets"]) == ((1, 12, 1) if faults else (0, 0, 0))
        result[name] = dict(**counts, packets=len(rows), packet_sha256=actual)
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    summary = json.dumps(compare(args.folder), indent=2)
    print(summary)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(summary + "\n", encoding="utf-8")
