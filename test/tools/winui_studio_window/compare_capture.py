"""Compare matched capture workspaces in DIPs and produce whole-window visual evidence."""

import json
import math
from pathlib import Path

from PIL import Image


# Text shaping varies between native WinUI and Uno. Dock edges and icon actions
# have explicit dimensions, so they use a much tighter tolerance.
LIMITS = {
    "CaptureModeButton": (14, 2, 12, 2), "QcModeButton": (14, 2, 12, 2),
    "QuickSourceButton": (16, 2, 16, 2), "LayoutScopesBtn": (12, 2, 12, 2),
    "InspectorPanel": (1, 1, 1, 14), "InputHeading": (2, 2, 10, 2),
    "InspectorScroller": (2, 2, 2, 14), "PinInspectorButton": (1, 1, 1, 1),
    "CloseInspectorButton": (1, 1, 1, 1),
}


def compare_bounds(reference, current, *, overlay=False):
    for name, limits in LIMITS.items():
        if overlay and name == "PinInspectorButton":
            if name in current or name in reference:
                raise ValueError("Pin action present on the narrow inspector")
            continue
        if overlay and name in {"InspectorPanel", "InspectorScroller"}:
            # Source-specific telemetry may occupy an extra row in the compact footer.
            # Its height affects only the lower edge of the drawer.
            limits = (*limits[:3], 28)
        a, b = reference[name], current[name]
        if len(a) != 4 or len(b) != 4 or any(
            not math.isfinite(x) or not math.isfinite(y) or abs(x - y) > limit
            for x, y, limit in zip(a, b, limits)
        ):
            raise ValueError(f"{name}: {a} versus {b}, limits {limits}")


def snapshot(folder, source, height=800, width=1280):
    with Image.open(folder / (source + ".bmp")) as bitmap:
        image = bitmap.convert("RGB")
    # RenderTargetBitmap may return physical pixels at the window's rasterization scale.
    # The capture hook separately enforces the paired client viewport in DIPs.
    # Fractional display scaling can round one physical edge up by one pixel.
    if image.width < width or image.height < height or abs(image.width - image.height * width / height) > 1:
        raise ValueError(f"{source}: unexpected client size {image.size}")
    image = image.resize((width, height), Image.Resampling.LANCZOS)
    for box in ((8, 0, 620, 42), (8, 45, width - 350, height - 70), (width - 325, 45, width - 10, height - 70), (8, height - 50, width - 10, height)):
        if image.crop(box).getcolors(8) is not None:
            raise ValueError(f"{source}: empty or incomplete client region {box}")
    return image


def compare(reference, candidate, output, height=800, width=1280):
    output.mkdir(parents=True, exist_ok=True)
    for source in ("test-signal", "rf-file", "rf-receiver"):
        filename = source + ".json"
        compare_bounds(json.loads((reference / filename).read_text()), json.loads((candidate / filename).read_text()),
                       overlay=width < 1180)
        for view in (source, source + "-stage") if width < 1180 else (source,):
            first, second = snapshot(reference, view, height, width), snapshot(candidate, view, height, width)
            pair = Image.new("RGB", (width * 2, height))
            pair.paste(first, (0, 0))
            pair.paste(second, (width, 0))
            pair.save(output / (view + ".png"))

    states = ("preview", "recording", "after-qc", "loss", "preview-menu")
    if any((folder / (state + ".bmp")).exists() for folder in (reference, candidate) for state in states):
        for state in states:
            if state == "preview-menu":
                menus = [json.loads((folder / "preview-menu.json").read_text()) for folder in (reference, candidate)]
                if menus[0] != menus[1] or menus[0]["width"] != 290:
                    raise ValueError(f"Preview menu width, language or choices differ: {menus}")
                with Image.open(reference / "preview-menu.bmp") as a, Image.open(candidate / "preview-menu.bmp") as b:
                    first, second = a.convert("RGB"), b.convert("RGB")
            else:
                first, second = (snapshot(folder, state, height, width) for folder in (reference, candidate))
            pair = Image.new("RGB", (first.width + second.width, max(first.height, second.height)))
            pair.paste(first)
            pair.paste(second, (first.width, 0))
            pair.save(output / (state + ".png"))


if __name__ == "__main__":
    import argparse
    cli = argparse.ArgumentParser(description=__doc__)
    for argument in ("reference", "candidate", "output"):
        cli.add_argument(argument, type=Path)
    cli.add_argument("--width", type=int, default=1280, choices=(1024, 1280))
    cli.add_argument("--height", type=int, default=800, choices=(640, 800))
    compare(**vars(cli.parse_args()))
