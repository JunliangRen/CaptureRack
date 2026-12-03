"""A two-carrier ADC input and framebuffer measurements for the Uno desktop tests."""

import math
import struct
import time

from PIL import ImageChops


def create_iq_steps(directory):
    """Four opposing I/Q levels at the start, then two constant levels after the midpoint."""
    path = directory / "quadrature_0.128msps.cu8"
    cycle = b"".join(bytes((128 + i, 128 + q)) * 64
                     for i, q in zip((-96, -32, 32, 96), (72, 24, -24, -72)))
    with path.open("wb") as stream:
        stream.write(cycle * 500)
        stream.write(bytes((192, 64)) * 128000)
    return path


def iq_trace_heights(image, bounds):
    """Find the flat steps of each trace, in sample order, as fractions of the plot height."""
    graph = image.convert("RGB").crop(bounds)
    red, green, blue = graph.split()
    result = []
    for dominant, other in ((green, blue), (blue, green)):
        mask = ImageChops.darker(ImageChops.subtract(dominant, red),
                                 ImageChops.subtract(dominant, other)).point(lambda v: 255 if v > 14 else 0)
        pixels = mask.tobytes()
        steps = []
        previous_row = -2
        for y in range(graph.height):
            row = pixels[y * graph.width:(y + 1) * graph.width]
            if row.count(255) < graph.width * .10:
                continue
            if y > previous_row + 1:
                steps.append(((row.index(255) + row.rindex(255)) / 2, y / graph.height))
            previous_row = y
        result.append([height for _, height in sorted(steps)])
    return result


def iq_canvas(image, left, right, heading, bottom):
    """Locate the first dark plot below its title, including thin grid lines."""
    xs = range(left, right, max(1, (right - left) // 10))
    first = last = None
    for y in range(heading + 8, bottom):
        if sum(max(image.getpixel((x, y))[:3]) <= 26 for x in xs) > len(xs) // 2:
            if first is None:
                first = y
            last = y
        elif last is not None and y - last > 6:
            if last - first > 50:
                break
            first = last = None
    if first is None or last - first <= 50:
        raise AssertionError("I/Q plot surface absent below its title")
    return left, first, right, last + 1


def require_iq_window(screenshot, bounds, *, stepped):
    expected = ([.8675, .6225, .3775, .1325], [.2244, .4081, .5919, .7756]) if stepped else ([.255], [.745])
    deadline = time.monotonic() + 12
    while True:
        measured = iq_trace_heights(screenshot(), bounds)
        if all(len(actual) == len(target) and all(abs(a - b) < .065 for a, b in zip(actual, target))
               for actual, target in zip(measured, expected)):
            return measured
        if time.monotonic() >= deadline:
            raise AssertionError(f"Rendered I/Q trace heights {measured}, expected {expected}")
        time.sleep(.12)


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
