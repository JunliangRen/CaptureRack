import json
from pathlib import Path
import subprocess


def verify_iq_flac(path, *, fixture, require_report=True):
    meta = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-show_streams", "-show_format", "-of", "json", path]))
    stream, = meta["streams"]
    assert stream["codec_name"] == "flac" and stream["channels"] == 2
    assert meta["format"]["tags"]["RF_SOURCE"] == "RTLSDR_IQ"
    decoded = subprocess.check_output(["ffmpeg", "-nostdin", "-v", "error", "-i", path, "-f", "u8", "pipe:1"])
    if fixture:
        tone = bytes((192, 128, 128, 192, 64, 128, 128, 64))
        assert decoded == tone * (len(decoded) // len(tone))
    assert len(decoded) == 2 * int(stream["duration_ts"]) > 0
    if not require_report and not Path(str(path) + ".json").exists():
        return
    report = json.loads(Path(str(path) + ".json").read_bytes())
    assert report["Error"] is None and report["QueueOverflows"] == 0 and report["DeviceDroppedIqPairs"] is None
    assert len(decoded) == 2 * report["WrittenIqPairs"]
    assert report["WrittenIqPairs"] == report["AcceptedIqPairs"] == report["ReceivedIqPairs"]
