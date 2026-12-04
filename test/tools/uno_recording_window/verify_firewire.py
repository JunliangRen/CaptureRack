"""Check the negotiated wire format, per-clip QC and independently decoded picture."""
import json
from pathlib import Path
import subprocess


def check_clips(folder, *, uno=False, device=None):
    paths = [Path(name) for name in json.loads((folder / "firewire-window.json").read_bytes())]
    inputs = [device] * 2 if device else [s for s in ("simulate:dv-pal", "simulate:hdv-188", "simulate:hdv-192") for _ in range(2)]
    assert len(paths) == len(set(paths)) == len(inputs)
    for path, source in zip(paths, inputs, strict=True):
        assert path.parent.resolve() == folder.resolve()
        size = path.stat().st_size
        assert size > 0
        stride = {"simulate:dv-pal": 0, "simulate:hdv-188": 188, "simulate:hdv-192": 192}.get(source)
        frames = None
        if uno:
            inspector = json.loads(Path(str(path) + ".inspector.json").read_bytes())
            assert inspector["id"] == source and source in inspector["device"], inspector
            assert inspector["displayed"] > 0 and inspector["format"] and inspector["statistics"], inspector
            report = json.loads(Path(str(path) + ".window-qc.json").read_bytes())
            assert Path(report["input_path"]) == path and report["success"], report
            analysis = report["analysis"]
            assert analysis["input_bytes"] == size and analysis["trailing_bytes"] == 0, report
            if path.suffix == ".dv":
                assert stride in (None, 0)
                stride = 0
                frames = analysis["frames"]
                assert frames > 0 and analysis["format_changes"] == 0
                assert analysis["first_frame"]["frame_bytes"] * frames == size
            else:
                saved_stride = {"ts188": 188, "ts192": 192}[report["format"]]
                assert stride in (None, saved_stride) and analysis["packets"] * saved_stride == size
                stride = saved_stride

        if stride:
            assert path.suffix == ".ts" and size % stride == 0
            with path.open("rb") as stream:
                for block in iter(lambda: stream.read(4096 * stride), b""):
                    assert all(value == 0x47 for value in block[stride - 188::stride])
        else:
            assert path.suffix == ".dv"
            if source == "simulate:dv-pal":
                assert size % 144000 == 0
        probe = subprocess.check_output(["ffprobe", "-v", "error", "-count_frames", "-select_streams", "v:0",
                                         "-show_entries", "stream=codec_name,nb_read_frames", "-of", "json", path])
        video = json.loads(probe)["streams"][0]
        if not device or not stride:
            assert video["codec_name"] == ("mpeg2video" if stride else "dvvideo"), (path, video)
        decoded = int(video["nb_read_frames"])
        assert decoded > 0 and (frames is None or frames == decoded), (path, video, frames)
    return [p.suffix for p in paths]
