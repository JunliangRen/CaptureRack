"""Read OS loopback PCM from a dedicated test endpoint while the real test receiver runs."""
import argparse
import array
import contextlib
import json
import math
import os
from pathlib import Path
import select
import statistics
import subprocess
import sys
import tempfile
import time

RATE = 48000
FREQUENCIES = (440, 660, 880, 1100, 330, 550)


def run(*args):
    return subprocess.check_output(args, text=True, timeout=15).strip()


def wait_for(probe, seconds=8):
    deadline = time.monotonic() + seconds
    while True:
        result = probe()
        if result:
            return result
        if time.monotonic() >= deadline:
            raise TimeoutError("Condition did not become true")
        time.sleep(0.1)


def add_sink(name):
    return run("pactl", "load-module", "module-null-sink", f"sink_name={name}", "rate=48000",
               "channels=2", f"sink_properties=device.description={name}")


@contextlib.contextmanager
def test_outputs():
    if sys.platform == "darwin":
        device = "BlackHole 2ch"
        previous = run("SwitchAudioSource", "-t", "output", "-c")
        wait_for(lambda: device in run("SwitchAudioSource", "-t", "output", "-a").splitlines(), 20)
        run("SwitchAudioSource", "-t", "output", "-s", device)
        try:
            wait_for(lambda: run("SwitchAudioSource", "-t", "output", "-c") == device)
            yield device, None
        finally:
            if previous and previous != device:
                run("SwitchAudioSource", "-t", "output", "-s", previous)
        return

    if sys.platform != "linux":
        raise ValueError("The verifier supports Linux and macOS")
    # Use a private server: removing test sinks must never change a user's desktop routing.
    with tempfile.TemporaryDirectory() as directory:
        path = Path(directory)
        socket = path / "native"
        env = dict(os.environ, PULSE_RUNTIME_PATH=directory, PULSE_STATE_PATH=directory,
                   PULSE_SERVER="unix:" + str(socket))
        config = path / "server.pa"
        config.write_text(f"load-module module-native-protocol-unix socket={socket} auth-anonymous=1\n")
        command = ["pulseaudio", "-n", "-F", str(config), "--daemonize=no", "--exit-idle-time=-1", "--disable-shm=yes"]
        if os.environ.get("CAPTURERACK_PULSE_MODULES"):
            command.append("--dl-search-path=" + os.environ["CAPTURERACK_PULSE_MODULES"])
        previous_server = os.environ.get("PULSE_SERVER")
        os.environ["PULSE_SERVER"] = env["PULSE_SERVER"]
        server = subprocess.Popen(command, env=env)
        try:
            wait_for(lambda: socket.exists())
            add_sink("CaptureRackA")
            add_sink("CaptureRackB")
            run("pactl", "set-default-sink", "CaptureRackA")
            yield "CaptureRackA", "CaptureRackB"
        finally:
            if previous_server is None:
                os.environ.pop("PULSE_SERVER", None)
            else:
                os.environ["PULSE_SERVER"] = previous_server
            server.terminate()
            server.wait(timeout=5)


def read_pcm(device):
    if sys.platform == "darwin":
        cmd = ["sox", "-q", "-D", "-t", "coreaudio", device, "-t", "raw", "-e", "signed",
               "-b", "16", "-c", "2", "-r", str(RATE), "-", "trim", "0", "0.35"]
        raw = subprocess.check_output(cmd, timeout=8)
    else:
        cmd = ["parecord", "-d", device + ".monitor", "--raw", "--channels=2", "--format=s16le",
               "--rate=48000", "--latency-msec=20"]
        # Bound the result in samples; timestamps can jump when a previously idle sink resumes.
        raw = bytearray()
        with subprocess.Popen(cmd, stdout=subprocess.PIPE) as recorder:
            try:
                deadline = time.monotonic() + 8
                while len(raw) < RATE * 4 * 0.35:
                    if not select.select([recorder.stdout], [], [], max(0, deadline - time.monotonic()))[0]:
                        raise TimeoutError(f"No loopback data from {device}")
                    chunk = os.read(recorder.stdout.fileno(), 8192)
                    if not chunk:
                        break
                    raw.extend(chunk)
            finally:
                recorder.terminate()
                recorder.wait(timeout=3)
    pcm = array.array("h", raw[:len(raw) // 4 * 4])
    if len(pcm) < RATE // 5 * 2:
        raise AssertionError(f"Short loopback read from {device}: {len(pcm)} samples")
    return analyze_pcm(pcm)


def analyze_pcm(pcm):
    # The generator repeats its 330/550 Hz table every 50 ms, with a phase flip at the seam.
    # Take the median of overlapping 20 ms windows to estimate amplitude independently of that phase.
    result = []
    for channel in (0, 1):
        start = len(pcm) // 4 // 2 * 2 + channel
        samples = pcm[start::2][:RATE // 8]
        power = sum(v * v for v in samples) / len(samples)
        spectrum = {}
        size = RATE // 50
        for hz in FREQUENCIES:
            phase = 2 * math.pi * hz / RATE
            basis = [(math.cos(i * phase), math.sin(i * phase)) for i in range(size)]
            amplitudes = []
            for offset in range(0, len(samples) - size + 1, size // 2):
                block = samples[offset:offset + size]
                cosine = sum(v * c for v, (c, _) in zip(block, basis))
                sine = sum(v * s for v, (_, s) in zip(block, basis))
                amplitudes.append(2 * math.hypot(cosine, sine) / size)
            spectrum[hz] = statistics.median(amplitudes)
        peak = max(spectrum, key=spectrum.get)
        other = max(amplitude for hz, amplitude in spectrum.items() if hz != peak)
        short_size = RATE // 200
        # A dominant-frequency median alone can conceal missing packets within the measured window.
        min_rms = min(math.sqrt(sum(v * v for v in samples[i:i + short_size]) / short_size)
                      for i in range(0, len(samples) - short_size + 1, short_size))
        result.append({"hz": peak if power > 4 else None, "amplitude": round(spectrum[peak]),
                       "other_amplitude": round(other), "rms": round(math.sqrt(power)),
                       "min_rms_5ms": round(min_rms)})
    return result


def matches_output(channels, frequencies, volumes):
    if len(channels) != 2 or len(frequencies) != 2 or len(volumes) != 2:
        return False
    for sample, hz, amplitude in zip(channels, frequencies, volumes):
        if hz == 0:
            if sample["rms"] > 2:
                return False
        elif (sample["hz"] != hz or not 0.78 * amplitude < sample["amplitude"] < 1.22 * amplitude
              or sample["other_amplitude"] > 0.20 * amplitude or sample["min_rms_5ms"] < 0.35 * amplitude):
            return False
    return True


def check_output(device, frequencies, volumes, seconds=11):
    deadline = time.monotonic() + seconds
    while True:
        channels = read_pcm(device)
        if matches_output(channels, frequencies, volumes):
            return channels
        if time.monotonic() >= deadline:
            raise AssertionError(f"{device}: expected tones {frequencies} at {volumes}, read {channels}")


def read_line(player):
    if not select.select([player.stdout], [], [], 8)[0]:
        raise TimeoutError("Speaker harness did not reply")
    line = player.stdout.readline().strip()
    if not line:
        raise RuntimeError(f"Speaker harness exited: {player.poll()}")
    return line


def verify(harness):
    rows = {}
    with test_outputs() as (first, second):
        player = subprocess.Popen(["dotnet", harness], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        def send(command):
            player.stdin.write(command + "\n")
            player.stdin.flush()
            return read_line(player)

        try:
            devices = {row["Name"]: row["Id"] for row in json.loads(read_line(player))}
            selected = devices[first]
            send("device " + selected)
            send("start")
            wait_for(lambda: send("status") == "Playing")
            def measure(key, target=first, hz=(440, 660), amplitude=(4096, 2916)):
                rows[key] = check_output(target, hz, amplitude)
                print(key, rows[key], flush=True)

            measure("explicit")
            send("volume 0.25")
            measure("quarter_gain", amplitude=(1024, 729))
            send("volume 0")
            measure("muted", hz=(0, 0), amplitude=(0, 0))
            send("volume 1")
            send("pair 1")
            measure("channels_3_4", hz=(880, 1100), amplitude=(5898, 4588))
            send("pair 2")
            measure("channels_5_6", hz=(330, 550), amplitude=(7209, 5243))
            send("pair 3")
            measure("channels_7_8", hz=(0, 0), amplitude=(0, 0))
            send("pair 0")
            if second:
                assert devices[second] != selected
                run("pactl", "set-default-sink", second)
                measure("pinned_after_default_change")
                measure("other_sink_silent", second, (0, 0), (0, 0))
                # Unplug the selected sink and recreate it with the same persistent ID.
                module = next(row.split()[0] for row in run("pactl", "list", "short", "modules").splitlines()
                              if "module-null-sink" in row and "sink_name=" + first in row)
                run("pactl", "unload-module", module)
                wait_for(lambda: send("status") == "Unavailable")
                measure("disconnected_no_fallback", second, (0, 0), (0, 0))
                add_sink(first)
                measure("reconnected")
                run("pactl", "set-default-sink", first)
            else:
                # On the Mac host, keep the installed loopback driver available for the window test.
                send("device CaptureRack.missing-output")
                wait_for(lambda: send("status") == "Unavailable")
                measure("missing_selection_no_fallback", first, (0, 0), (0, 0))
                send("device " + selected)
                measure("reselected")
            send("default")
            measure("default")
            if second:
                run("pactl", "set-default-sink", second)
                measure("follow_default", second)
                measure("retired_silent", first, (0, 0), (0, 0))
            send("stop")
            measure("stopped", second or first, (0, 0), (0, 0))
            player.stdin.write("exit\n")
            player.stdin.flush()
            if player.wait(timeout=5):
                raise RuntimeError("Speaker harness failed to close")
        finally:
            if player.poll() is None:
                player.kill()
            player.wait(timeout=5)
    return rows


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("harness", type=Path)
    parser.add_argument("evidence", type=Path)
    args = parser.parse_args()
    result = verify(args.harness.resolve())
    args.evidence.parent.mkdir(parents=True, exist_ok=True)
    args.evidence.write_text(json.dumps(result, indent=2) + "\n")
