"""Compare published DeckLink media and per-clip QC from either desktop host."""
import json
from pathlib import Path


def verify_card_clips(evidence, card, name, count):
    assert card["Name"] == name, card
    paths = list(map(Path, card["paths"]))
    assert len(paths) == len(set(paths)) == count, card
    valid = empty = 0
    for path in paths:
        assert path.parent == evidence and path.is_file(), path
        report = json.loads(path.with_suffix(".capture.json").read_bytes())
        capture, qc = report["capture"], report["qc"]
        assert Path(report["file"]) == path and report["fileBytes"] == path.stat().st_size, report
        assert (capture["device"], capture["videoSource"], capture["audioSource"]) == (
            name, card.get("selectedVideo", card["VideoInput"]), card.get("selectedAudio", card["AudioInput"])), capture
        assert not capture["captureError"] and not capture["missingVideoFrames"] and not capture["inputModeChanged"], capture
        assert qc["status"] == "Passed" and not qc["problems"], qc
        assert capture["expected"]["videoFrames"] == qc["decoded"]["videoFrames"] > 0, report
        samples = qc["decoded"]["audioSampleFrames"]
        assert capture["expected"]["audioSampleFrames"] == samples >= 0, report
        print(f"{path.name}: {capture['validVideoFrames']} valid frames, {capture['noInputFrames']} no-input frames, "
              f"{samples} PCM sample frames")
        assert capture["validVideoFrames"] + capture["noInputFrames"] == qc["decoded"]["videoFrames"], capture
        valid += capture["validVideoFrames"]
        empty += capture["noInputFrames"]
    if valid and empty:
        return "mixed-signal"
    return "valid-input" if valid else "no-input"
