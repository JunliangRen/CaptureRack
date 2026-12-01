import hashlib
import json
from pathlib import Path
import struct
import sys
import tempfile
import unittest
import zipfile
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools"))
from release import verify, verify_bundle_decoder


class ReleaseTests(unittest.TestCase):
    def test_bundle_decoder_checks_real_payload_and_ignores_symlinks(self):
        digest = hashlib.sha256(b"official").hexdigest()
        lock = {"files": {"decoder.dll": digest}, "native": {"osx-arm64": {"native.dylib": digest}}}
        base = "CaptureRack.app/Contents/"
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "bundle.zip"
            for native in (b"official", b"altered", None):
                with zipfile.ZipFile(path, "w") as archive:
                    archive.writestr(base + "Resources/decoder.dll", b"official")
                    link = zipfile.ZipInfo(base + "MacOS/decoder.dll")
                    link.external_attr = 0o120777 << 16
                    archive.writestr(link, "../Resources/decoder.dll")
                    if native is not None:
                        archive.writestr(base + "MacOS/native.dylib", native)
                with zipfile.ZipFile(path) as archive:
                    if native == b"official":
                        verify_bundle_decoder(archive, base, lock)
                    else:
                        with self.assertRaises(ValueError):
                            verify_bundle_decoder(archive, base, lock)

    def test_windows_package_rejects_wrong_identity_architecture_dependency_and_symbols(self):
        commit = "a" * 40
        exe = bytearray(96)
        exe[:2] = b"MZ"
        struct.pack_into("<I", exe, 60, 64)
        exe[64:68] = b"PE\0\0"
        struct.pack_into("<H", exe, 68, 0xaa64)
        deps = json.dumps({"runtimeTarget": {"name": "net11.0/win-arm64"}, "libraries": {"NAudio.Wasapi/2.3.0": {}, "realtime-test": {}}})
        files = {}
        for app in ("App", "Probe"):
            prefix = f"{app}/CaptureRack.{app}"
            files[prefix + ".exe"] = exe
            files[prefix + ".dll"] = ("0.7.0+" + commit).encode()
            files[prefix + ".deps.json"] = deps
            for name in ("CaptureRack.Audio", "NAudio.Wasapi", "CaptureRack.DeckLink", "rtlsdr"):
                files[f"{app}/{name}.dll"] = b"dependency"
        files["App/decoder.dll"] = b"dependency"
        with tempfile.TemporaryDirectory() as temp:
            lock = Path(temp) / "lock.json"
            digest = hashlib.sha256(b"dependency").hexdigest()
            lock.write_text(json.dumps({"package": "realtime-test", "files": {}, "native": {"win-arm64": {"decoder.dll": digest}},
                "rtl-sdr": {"win-arm64": {"rtlsdr.dll": digest}, "common": {}}, "wasapi": {
                "package": "NAudio.Wasapi/2.3.0", "sha256": {"App": digest, "Probe": digest}}}))
            override = patch("release.LOCK", lock)
            override.start()
            self.addCleanup(override.stop)
            path = Path(temp) / "CaptureRack-win-arm64.zip"
            def pack(entries):
                with zipfile.ZipFile(path, "w") as archive:
                    for name, content in entries.items():
                        archive.writestr(name, content)
            pack(files)
            verify(path, "0.7.0", commit)
            for version, sha in (("0.7.1", commit), ("0.7.0", "b" * 40)):
                with self.assertRaises(ValueError):
                    verify(path, version, sha)
            for entries in (files | {"App/decoder.dll": b"wrong architecture"},
                            files | {"App/debug.PdB": b""},
                            files | {"Probe/CaptureRack.Probe.exe": bytes(exe[:68]) + b"\x64\x86"},
                            files | {"App/NAudio.Wasapi.dll": b"replaced"},
                            files | {"Probe/rtlsdr.dll": b"replaced"},
                            {k: v for k, v in files.items() if k != "App/NAudio.Wasapi.dll"}):
                pack(entries)
                with self.assertRaises((KeyError, ValueError)):
                    verify(path, "0.7.0", commit)


if __name__ == "__main__":
    unittest.main()
