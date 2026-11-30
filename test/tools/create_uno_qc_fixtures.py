"""Generate the small offline QC inputs used for desktop acceptance tests."""

import argparse
from pathlib import Path
import subprocess


def create_fixtures(directory):
    directory.mkdir(parents=True, exist_ok=True)
    # Three video frames at 25 fps and 0.12 s of stereo PCM at 48 kHz.
    subprocess.run([
        "ffmpeg", "-nostdin", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=25:duration=0.12",
        "-f", "lavfi", "-i", "sine=frequency=1000:sample_rate=48000:duration=0.12",
        "-c:v", "prores_ks", "-profile:v", "1", "-pix_fmt", "yuv422p10le", "-field_order", "progressive",
        "-ac", "2", "-c:a", "pcm_s16le",
        str(directory / "clean.mov")
    ], check=True)

    # PID 0x100 skips one continuity counter at packet 70. Following packets
    # continue from that counter, yielding exactly one transport warning.
    with (directory / "continuity.ts").open("wb") as stream:
        for index in range(128):
            counter = (index + (index >= 70)) % 16
            stream.write(bytes([0x47, 0x01, 0x00, 0x10 | counter]) + b"\xff" * 184)

    # 525/60 standard-definition DV has ten DIF sequences per frame. Append
    # only the first 79 bytes of the following frame to exercise truncation.
    frame = bytearray(120000)
    for sequence in range(10):
        offset = sequence * 12000
        frame[offset:offset + 4] = bytes([0x1F, sequence * 16 + 7, 0, 0x3F])
    (directory / "truncated.dv").write_bytes(frame + frame[:79])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="fixture output directory")
    create_fixtures(parser.parse_args().directory)
