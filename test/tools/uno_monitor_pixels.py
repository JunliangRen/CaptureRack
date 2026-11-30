"""Read the colour bars, PCM meter fills and luma trace from a rendered Uno desktop screenshot."""

import itertools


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


def meter_lengths(image, left, right, pcm_y):
    def length(y):
        lengths = []
        for colored, group in itertools.groupby(range(left, right), lambda x: vivid(image.getpixel((x, y)))):
            if colored:
                lengths.append(sum(1 for _ in group))
        return max(lengths, default=0)
    rows = [length(y) for y in range(pcm_y, min(image.height, pcm_y + 65))]
    return [max(group) for active, group in itertools.groupby(rows, lambda v: v > 30) if active]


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
