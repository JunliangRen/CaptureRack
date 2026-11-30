using CaptureRack.Core;
using System.Diagnostics;

namespace CaptureRack.DeckLink;

// One FFmpeg filter graph for each continuous interlaced preview stream.
internal sealed class BobWeaver : IDisposable
{
    private readonly Process process;
    private readonly Stream input;
    private readonly Stream output;
    private readonly Timer watchdog;
    private readonly int frameBytes;
    public bool DoubleRate { get; }
    internal int ProcessId => process.Id;

    public BobWeaver(int width, int height, bool topFirst, bool doubleRate, long fieldInterval)
    {
        DoubleRate = doubleRate;
        frameBytes = checked(width * height * 4);
        var executable = FfmpegTools.FindTool("ffmpeg") ?? throw new FileNotFoundException("ffmpeg");
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        var graph = $"format=gbrp,{FfmpegTools.BobWeaver(topFirst, doubleRate)},format=bgra";
        double rate = fieldInterval > 0 ? Stopwatch.Frequency / (2d * fieldInterval) : 25;
        string frameRate = rate.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        string[] args = ["-hide_banner", "-loglevel", "error", "-probesize", "32", "-analyzeduration", "0",
            "-fpsprobesize", "0", "-f", "rawvideo", "-pixel_format", "bgra", "-video_size", $"{width}x{height}",
            "-framerate", frameRate, "-blocksize", frameBytes.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", "pipe:0",
            "-filter_threads", "2", "-vf", graph, "-threads", "1", "-fps_mode", "passthrough",
            "-f", "rawvideo", "-flush_packets", "1", "pipe:1"];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        process = Process.Start(start) ?? throw new IOException("FFmpeg BWDIF");
        input = process.StandardInput.BaseStream;
        output = process.StandardOutput.BaseStream;
        watchdog = new Timer(_ => Kill());
    }

    public void Write(byte[] frame)
    {
        watchdog.Change(3000, Timeout.Infinite);
        try { input.Write(frame, 0, frameBytes); input.Flush(); }
        finally { watchdog.Change(Timeout.Infinite, Timeout.Infinite); }
    }

    public void Read(byte[] frame)
    {
        watchdog.Change(3000, Timeout.Infinite);
        try { output.ReadExactly(frame, 0, frameBytes); }
        finally { watchdog.Change(Timeout.Infinite, Timeout.Infinite); }
    }

    public void EndInput() => input.Close();

    private void Kill(bool waitForExit = false)
    {
        try
        {
            if (process.HasExited) return;
            process.Kill();
            // Kill is asynchronous. Let the child release its resources before the next preview starts.
            if (waitForExit) process.WaitForExit(3000);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        watchdog.Dispose();
        Kill(waitForExit: true);
        input.Dispose();
        output.Dispose();
        process.Dispose();
    }
}
