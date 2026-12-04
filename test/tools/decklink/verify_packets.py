"""Run real DeckLink SDK packet vtables through the production Unix bridge and managed recording path."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def main():
    repo = Path(__file__).resolve().parents[3]
    mac = sys.platform == "darwin"
    sdk = repo / "third_party" / "decklink" / "16.0" / ("Mac" if mac else "Linux")
    with tempfile.TemporaryDirectory(prefix="decklink-sdk-") as tmp:
        library = Path(tmp) / ("packets.dylib" if mac else "packets.so")
        subprocess.run(["c++", "-std=c++17", "-O2", "-fPIC", "-dynamiclib" if mac else "-shared",
                        "-I", str(sdk), str(Path(__file__).with_name("Packets.cpp")),
                        str(sdk / "DeckLinkAPIDispatch.cpp"), *(["-framework", "CoreFoundation"] if mac else ["-ldl"]),
                        "-pthread", "-o", str(library)], check=True)
        subprocess.run(["dotnet", "test", "test/CaptureRack.Monitoring.UT", "-c", "Release",
                        "--filter", "FullyQualifiedName~UnixSdkBorrowedVideoAndPcmReachTwoSeparateMovies"],
                       cwd=repo, env=dict(os.environ, CAPTURERACK_DECKLINK_FIXTURE=str(library)), check=True)


if __name__ == "__main__":
    main()
