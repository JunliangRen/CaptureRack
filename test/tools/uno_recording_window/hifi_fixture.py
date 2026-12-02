"""Stereo NTSC VHS Hi-Fi RF with a carrier-loss interval for desktop playback acceptance."""
from array import array
import math
import sys


def stereo_fixture(path, durations=(1.8, 1.8, 1.8)):
    # One periodic 50 ms block of two FM carriers with independent stereo tones.
    samples = array("h")
    for index in range(400000):
        t = 2 * math.pi * index / 8000000
        samples.append(round(6000 * (math.cos(1300000 * t + 30 * math.sin(440 * t)) +
                                     math.cos(1700000 * t + 25 * math.sin(660 * t)))))
    if sys.byteorder != "little":
        samples.byteswap()
    tone = samples.tobytes()
    with path.open("wb") as f:
        for block, seconds in zip((tone, bytes(len(tone)), tone), durations, strict=True):
            for _ in range(round(seconds * 20)):
                f.write(block)
