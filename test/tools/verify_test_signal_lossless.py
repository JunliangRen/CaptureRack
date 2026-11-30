"""Decode matching test-signal MOV and FFV1 recordings against the native Windows reference."""

import argparse
from array import array
from fractions import Fraction
import hashlib
import json
from pathlib import Path
import subprocess


# Source indices and SHA-256 of the ordered decoded frame hashes followed by the channel hashes.
# Recorded by TestSignal.Session and PreviewRecorder on Windows x64 at 2b115226.
REFERENCES = {
    "normal": (1, 80, 2, "d44d1d0ce0a188c9c68b6f97e0fc4e31e33f02fb6fbd48926c0eb9dfe809cbee"),
    "timing-faults": (1, 80, 2, "7b02543d360bd372b7f038f1bce07d4149aa2394b935598c66ea74375780609b"),
    "after-reset": (75, 85, 2, "f894689ca1bc0ae4cd2f7a09f8b2318acad9a587b1fd60902637a42e99a012d4"),
    "multichannel": (1, 80, 8, "01d8df8369dcba2af3b22a64960d7d3788b304f0eee2687b58784d3666e0477e"),
    "multichannel-active": (151, 158, 8, "2bacd210013811bf2969c6b1db3a0a30a6b971d7aeab1419bc794ee511fdc07f"),
}
FRAME_TIME = Fraction(1001, 30000)
BLACK_FRAME = hashlib.sha256(b"\x40\x00" * (720 * 486) + b"\x00\x02" * (720 * 486)).hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def load_report(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def decode(path, name, codec, audio_codec="pcm_s16le"):
    first, last, channels, _ = REFERENCES[name]
    fault = name == "timing-faults"
    indices = [i for i in range(first, last + 1) if not (fault and i == 30)]
    sample_count = (last + 1) * 48000 * 1001 // 30000 - first * 48000 * 1001 // 30000
    # FFV1 passes through a millisecond-time-base Matroska stream before container finalization.
    tolerance = Fraction(1, 1000) if codec == "ffv1" else 0
    data = json.loads(subprocess.check_output([
        "ffprobe", "-v", "error", "-apply_cropping", "0", "-show_frames", "-show_streams", "-show_entries",
        "stream=codec_type,codec_name,pix_fmt,width,height,field_order,r_frame_rate,time_base,sample_rate,channels:"
        "frame=media_type,pts,pkt_dts,duration,pkt_duration,nb_samples,interlaced_frame,top_field_first", "-of", "json", path,
    ]))
    video, audio = data["streams"]
    require((video["codec_name"], video["width"], video["height"], video["pix_fmt"], video["field_order"]) ==
            (codec, 720, 486, "yuv422p10le", "bt"), f"{path}: unexpected video stream {video}")
    require((audio["codec_name"], int(audio["sample_rate"]), audio["channels"]) == (audio_codec, 48000, channels),
            f"{path}: unexpected audio stream {audio}")
    video_frames = [f for f in data["frames"] if f["media_type"] == "video"]
    require(len(video_frames) == len(indices), f"{path}: decoded {len(video_frames)} pictures")
    video_unit = Fraction(video["time_base"])
    # After the source audio clock resets, raw MOV preserves its 100 ms lead with an edit list.
    # Windows live encoding instead uses its first received packet (video here) as the clip origin.
    video_start = Fraction(1, 10) if name == "after-reset" and codec == "v210" else 0
    deviations = []
    durations = []
    for position, (index, frame) in enumerate(zip(indices, video_frames)):
        require((frame["interlaced_frame"], frame["top_field_first"]) == (1, 0),
                f"{path}: incorrect field flags at input frame {index}")
        delta = abs(frame["pts"] * video_unit - video_start - (index - first) * FRAME_TIME)
        require(delta <= tolerance, f"{path}: input frame {index} time differs by {float(delta):.6f}s")
        require(frame["pkt_dts"] == frame["pts"], f"{path}: decoded picture {index} DTS differs from PTS")
        duration = frame.get("duration", frame.get("pkt_duration"))
        if duration is not None:
            slots = indices[position + 1] - index if position + 1 < len(indices) else 1
            # MOV extends the preceding sample at a gap. Matroska can retain the nominal block duration.
            targets = (slots,) if codec == "v210" else (1, slots)
            require(any(abs(duration * video_unit - n * FRAME_TIME) <= tolerance for n in targets),
                    f"{path}: incorrect duration at input frame {index}")
        durations.append(duration)
        deviations.append(delta)
    audio_samples = 0
    audio_error = 0
    audio_frames = [f for f in data["frames"] if f["media_type"] == "audio"]
    for frame in audio_frames:
        require(frame["pkt_dts"] == frame["pts"], f"{path}: PCM DTS differs from PTS at sample {audio_samples}")
        delta = abs(frame["pts"] * Fraction(audio["time_base"]) - Fraction(audio_samples, 48000))
        require(delta <= tolerance, f"{path}: PCM timestamp differs by {float(delta):.6f}s at sample {audio_samples}")
        audio_error = max(audio_error, delta)
        audio_samples += frame["nb_samples"]
    require(audio_samples == sample_count, f"{path}: decoded {audio_samples} PCM sample frames, expected {sample_count}")

    command = ["ffmpeg", "-nostdin", "-v", "error", "-xerror", "-apply_cropping", "0", "-i", path]
    rows = subprocess.check_output(command + [
        "-map", "0:v:0", "-fps_mode", "passthrough", "-c:v", "rawvideo", "-pix_fmt", "yuv422p10le",
        "-threads:v", "1", "-f", "framehash", "-hash", "sha256", "pipe:1",
    ], text=True).splitlines()
    hashes = [row.rsplit(",", 1)[-1].strip() for row in rows if row and not row.startswith("#")]
    require(len(hashes) == len(indices), f"{path}: video decoder emitted {len(hashes)} pictures")
    black_indices = [i for i, digest in zip(indices, hashes) if digest == BLACK_FRAME]
    require(black_indices == (list(range(45, 57)) if fault else []), f"{path}: black input frames {black_indices}")
    pcm = subprocess.check_output(command + ["-map", "0:a:0", "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1"])
    require(len(pcm) == sample_count * channels * 2, f"{path}: decoded {len(pcm)} PCM bytes")
    if fault:
        start = (45 * 48000 * 1001 // 30000 - first * 48000 * 1001 // 30000) * channels * 2
        end = (57 * 48000 * 1001 // 30000 - first * 48000 * 1001 // 30000) * channels * 2
        require(not any(pcm[start:end]) and any(pcm[:start]) and any(pcm[end:]), f"{path}: no-input PCM interval")
    samples = array("H")
    samples.frombytes(pcm)
    channel_hashes = [hashlib.sha256(samples[channel::channels]).hexdigest() for channel in range(channels)]
    if name == "multichannel-active":
        silence = hashlib.sha256(bytes(sample_count * 2)).hexdigest()
        require(len(set(channel_hashes[:6])) == 6 and silence not in channel_hashes[:6] and
                channel_hashes[6:] == [silence, silence], f"{path}: expected six distinct tones and two silent channels")

    sidecar = load_report(path.with_suffix(".capture.json"))
    capture = sidecar["capture"]
    require(sidecar["qc"]["status"] == "Passed" and not sidecar["qc"]["problems"] and
            sidecar["fileBytes"] == path.stat().st_size, f"{path}: invalid QC report")
    require(sidecar["file"].replace("\\", "/").split("/")[-1] == path.name, f"{path}: report path {sidecar['file']}")
    counts = (capture["missingVideoFrames"], capture["noInputFrames"], capture["timestampRegressions"],
              capture["validVideoFrames"], capture["videoSignalLossCount"])
    require(counts == ((1, 12, 1, 67, 1) if fault else (0, 0, 0, len(indices), 0)), f"{path}: capture counters {counts}")
    require(capture["audioPackets"] == last - first + 1 and
            sidecar["qc"]["decoded"] == {"videoFrames": len(indices), "audioSampleFrames": sample_count},
            f"{path}: capture or QC counts differ")
    if capture["timing"] is not None:
        require(capture["timing"]["audioTimestampResets"] == int(fault), f"{path}: reported audio clock resets differ")
    if fault:
        loss, = capture["videoSignalLosses"]
        require(loss["elapsed"] == "00:00:01.5015000" and loss["duration"] == "00:00:00.4004000" and loss["restored"],
                f"{path}: incorrect signal loss interval {loss}")
    if codec == "ffv1":
        report = load_report(Path(str(path) + ".encoding.json"))
        require((report["codec"], report["audioCodec"], report["deinterlaced"], report["decodeStatus"],
                 report["decodedVideoFrames"], report["decodedAudioSampleFrames"], report["captureEstimatedMissingVideoFrames"],
                 report["queueRejectedPackets"]) == ("Ffv1", "flac" if audio_codec == "flac" else "pcm", False, "completed", len(indices), sample_count, int(fault), 0),
                f"{path}: encoder counters or QC status differ")
    return dict(file=path.name, video_time_base=video["time_base"], video_pts=[f["pts"] for f in video_frames],
                video_duration=durations, audio_start_pts=audio_frames[0]["pts"], audio_time_base=audio["time_base"],
                max_video_pts_error_ms=float(max(deviations) * 1000), max_audio_pts_error_ms=float(audio_error * 1000),
                field_order=video["field_order"], black_input_frames=black_indices, video_sha256=hashes,
                pcm_sample_frames=sample_count, pcm_channel_sha256=channel_hashes)


def compare(raw_dir, encoded_dir):
    result = {}
    for name, (_, _, _, reference) in REFERENCES.items():
        raw = decode(raw_dir / (name + ".mov"), name, "v210")
        paths = [p for p in encoded_dir.glob(name + ".*") if p.suffix in (".mov", ".mp4", ".mkv")]
        require(len(paths) == 1, f"Expected one published FFV1 file for {name}, found {paths}")
        encoded = decode(paths[0], name, "ffv1")
        for key in ("video_sha256", "pcm_channel_sha256"):
            for position, (original, actual) in enumerate(zip(raw[key], encoded[key]), 1):
                require(original == actual, f"{paths[0]}: {key} #{position} differs from raw MOV")
        digest = hashlib.sha256(bytes.fromhex("".join(raw["video_sha256"] + raw["pcm_channel_sha256"]))).hexdigest()
        require(digest == reference, f"{name}: decoded content SHA-256 {digest}, expected Windows reference {reference}")
        result[name] = dict(reference_sha256=digest, raw=raw, ffv1=encoded)
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("raw_dir", type=Path)
    parser.add_argument("encoded_dir", type=Path)
    parser.add_argument("--flac-dir", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    result = compare(args.raw_dir, args.encoded_dir)
    if args.flac_dir:
        name = "multichannel-active"
        movie, = (p for p in args.flac_dir.glob(name + ".*") if p.suffix in (".mov", ".mp4", ".mkv"))
        flac = decode(movie, name, "ffv1", "flac")
        for key in ("video_sha256", "pcm_channel_sha256"):
            require(flac[key] == result[name]["raw"][key], f"{movie}: {key} differs from raw MOV")
        result[name]["ffv1_flac"] = flac
    evidence = json.dumps(result, indent=2)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(evidence + "\n", encoding="utf-8", newline="\r\n")
    else:
        print(evidence)
