"""Set up the two-monitor layout on the dedicated Xvfb test server."""
import subprocess


def configure():
    # This runner owns an isolated 2800x1050 Xvfb server. Assign its output to the
    # first monitor to replace the automatic monitor covering the entire root.
    subprocess.run(["xrandr", "--setmonitor", "Studio", "1400/350x1050/260+0+0", "screen"], check=True)
    subprocess.run(["xrandr", "--setmonitor", "Preview", "1400/350x1050/260+1400+0", "none"], check=True)
    print(subprocess.check_output(["xrandr", "--listactivemonitors"], text=True), flush=True)


if __name__ == "__main__":
    configure()
