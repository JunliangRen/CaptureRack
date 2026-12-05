"""Check the report on disk after closing a real desktop window during foreground QC."""

import json
import shutil
import subprocess


def verify_qc_close(app, directory, media, env):
    directory.mkdir()
    source = directory / "closing.mov"
    shutil.copyfile(media, source)
    with (directory / "window.log").open("wb") as log:
        subprocess.run([app], env=dict(env, CAPTURERACK_CLOSE_QC_FILE=str(source),
                       CAPTURERACK_STUDIO_CHECK=str(directory), CAPTURERACK_WINDOW_CHECK=str(directory),
                       CAPTURERACK_UNO_PREFERENCES=str(directory / "settings.json")),
                       timeout=40, check=True, stdout=log, stderr=subprocess.STDOUT)
    if (error := directory / "error.txt").exists():
        raise AssertionError(error.read_text(encoding="utf-8-sig"))
    verify_cancelled_report(source)


def verify_cancelled_report(source):
    report = json.loads(source.with_suffix(".capture.json").read_bytes())
    assert report["file"] == str(source), report
    assert source.stat().st_size == report["fileBytes"], report
    assert report["qc"]["status"] == "Cancelled" and report["qc"]["decoded"] is None, report
