"""A two-carrier ADC input and framebuffer measurements for the Uno desktop tests."""

import math
import struct
import time

from PIL import ImageChops


def create_carriers(directory):
    # The peak moves from 1/4 to 1/2 of Nyquist at the midpoint. The sample
    # rates and amplitudes are deliberately small so CI needs no private media.
    path = directory / "carriers_0.128msps.s16"
    with path.open("wb") as stream:
        for period, amplitude in ((8, 256), (4, 128)):
            cycle = struct.pack("<" + "h" * period, *(
                64 * round(amplitude * math.sin(2 * math.pi * n / period)) for n in range(period)))
            stream.write(cycle * (20 * 128000 // period))
    return path


def fft_peak(image, bounds):
    plot = image.convert("RGB").crop(bounds)
    red, green, blue = plot.split()
    # A one-DIP trace crossing two device pixels can be half as bright as the
    # configured gold. Both R and G still exceed B when the trace overlays
    # a blue history line. Neutral axis text and blue trails alone do not.
    mask = ImageChops.subtract(ImageChops.darker(red, green), blue).point(lambda v: 255 if v >= 20 else 0)
    # These bin-centred tones have a flat -120 dBFS floor except near their
    # harmonics. It supplies the plotted frequency span in actual pixels.
    rows = mask.tobytes()
    floor = max(range(plot.height // 2, plot.height),
                key=lambda y: rows.count(255, y * plot.width, (y + 1) * plot.width))
    line = rows[floor * plot.width:(floor + 1) * plot.width]
    if line.count(255) < plot.width * .55:
        return None
    left, right = line.index(255), line.rindex(255)
    trace = mask.crop((left, 0, right + 1, floor + 1))
    _, high, _, _ = trace.getbbox()
    if floor - high < plot.height // 3:
        return None
    crest = trace.crop((0, high, trace.width, high + 3)).getbbox()
    return (crest[0] + crest[2]) / (2 * (right - left)) if crest else None


def require_carrier(screenshot, bounds, expected):
    deadline = time.monotonic() + 12
    last = None
    while time.monotonic() < deadline:
        last = fft_peak(screenshot(), bounds)
        if last is not None and abs(last - expected) < .025:
            return last
        time.sleep(.12)
    raise AssertionError(f"Rendered carrier position {last}, expected {expected} of Nyquist")
