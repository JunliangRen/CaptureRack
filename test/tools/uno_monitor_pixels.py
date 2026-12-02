"""Read the colour bars, PCM meter fills and luma trace from a rendered Uno desktop screenshot."""

import itertools

from PIL import ImageChops


def pcm_tone_peaks(image, bounds):
    """Read the two carrier crests from the plotted 256-band, 0–24 kHz spectrum."""
    red, green, blue = image.convert("RGB").crop(bounds).split()
    mask = ImageChops.subtract(green, ImageChops.lighter(red, blue)).point(lambda v: 255 if v >= 25 else 0)
    extent = mask.getbbox()
    if not extent or extent[2] - extent[0] < mask.width * .8:
        return None
    left, _, right, _ = extent
    pitch = (right - left - 1) / 255
    def top(band):
        x = left + round(band * pitch)
        strip = mask.crop((x, 0, x + 1, mask.height)).getbbox()
        return strip[1] if strip else mask.height
    # Each peak must stand above the valley between the tones and the outer
    # flanks. An empty trace or a single broad peak cannot satisfy both tests.
    crests = [min(top(b + dx) for dx in (-.16, 0, .16)) for b in (4, 7)]
    shoulders = [top(b) for b in (2, 5.6, 9)]
    if any(min(shoulders[i:i+2]) - y < max(3, mask.height * .018) for i, y in enumerate(crests)):
        return None
    if max(crests) >= mask.height * .35:
        return None
    return dict(bands=[4, 7], peak_y=crests, shoulder_y=shoulders, plot_width=right - left)


def chart_span(image, y, left, right):
    # Identify the six coloured SMPTE bars in order. This also catches swapped red/blue.
    def channels(x):
        rgb = image.getpixel((x, y))
        return tuple(i for i in range(3) if max(rgb) - rgb[i] < 45) if max(rgb) - min(rgb) > 90 else ()
    runs = []
    for color, group in itertools.groupby(range(left, right), channels):
        points = list(group)
        if len(points) >= 5 and color:
            runs.append((color, points[0], points[-1] + 1))
    pattern = [(0, 1), (1, 2), (1,), (0, 2), (0,), (2,)]
    for i in range(len(runs) - 5):
        if [r[0] for r in runs[i:i+6]] == pattern:
            first, last = runs[i], runs[i+5]
            return max(left, first[1] - (first[2] - first[1])), last[2]
    return None


def rail_lengths(image, bounds):
    """Heights of the contiguous gradient fills, excluding text, routing pills and peak holds."""
    left, top, right, bottom = map(round, bounds)
    crop = image.crop((left, top, right, bottom)).convert("RGB")
    heights = []
    for x in range(crop.width):
        pixels = (vivid(crop.getpixel((x, y))) for y in range(crop.height))
        heights.append(max((sum(1 for _ in run) for colored, run in itertools.groupby(pixels) if colored), default=0))
    return [max(run) for active, run in itertools.groupby(heights, lambda value: value > 12) if active]


def vivid(rgb):
    return max(rgb) > 115 and max(rgb) - min(rgb) > 65


def trace_pixels(image, bounds):
    waveform = image.crop(bounds)
    return sum(count for count, (r, g, b) in waveform.getcolors(waveform.width * waveform.height)
               if g > 135 and g > r + 15 and g > b + 8)


def parade_traces(image, bounds):
    """Count the independently coloured traces on a scopes-only waveform, excluding its controls."""
    area = image.crop(bounds)
    totals = [0, 0, 0]
    for count, rgb in area.getcolors(area.width * area.height):
        for channel in range(3):
            if rgb[channel] > 155 and all(rgb[channel] > rgb[i] + 23 for i in range(3) if i != channel):
                totals[channel] += count
    return totals


def chroma_points(image, bounds):
    area = image.crop(bounds)
    return sum(count for count, (r, g, b) in area.getcolors(area.width * area.height)
               if g > 115 and g >= b - 5 and min(g, b) > r + 12)
