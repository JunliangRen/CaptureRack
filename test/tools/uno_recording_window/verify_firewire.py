"""Check the saved wire format and the decodable picture of both clips from each input."""
import json
from pathlib import Path
import subprocess


def check_clips(folder):
    paths = [Path(name) for name in json.loads((folder / "firewire-window.json").read_bytes())]
    assert len(set(paths)) == 6
    for path, stride in zip(paths, (0, 0, 188, 188, 192, 192), strict=True):
        assert path.parent.resolve() == folder.resolve()
        data = path.read_bytes()
        if stride:
            assert path.suffix == ".ts" and len(data) % stride == 0
            assert all(value == 0x47 for value in data[stride - 188::stride])
        else:
            assert path.suffix == ".dv" and len(data) % 144000 == 0
        probe = subprocess.check_output(["ffprobe", "-v", "error", "-count_frames", "-select_streams", "v:0",
                                         "-show_entries", "stream=codec_name,nb_read_frames", "-of", "json", path])
        video = json.loads(probe)["streams"][0]
        assert video["codec_name"] == ("mpeg2video" if stride else "dvvideo"), (path, video)
        assert int(video["nb_read_frames"]) > 0, (path, video)
    return [p.suffix for p in paths]
