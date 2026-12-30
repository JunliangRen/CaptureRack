using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CaptureRack.SignalCapture;

public sealed record RfPlaybackFile(string Path, long Samples, int Rate, bool IsIq, int ContainerRate = 0, uint CenterFrequency = 0, bool IsHifiRecording = false)
{
    internal const int DefaultRtlSampleRate = 1_024_000;
    public const double MinimumRateMsps = 1d / 1_000_000;
    public const double MaximumRateMsps = int.MaxValue / 1_000_000d;
    public static readonly string[] Extensions = [".flac", ".ldf", ".s16", ".raw", ".cu8"];
    public double RateMsps => Rate / 1_000_000d;
    public double DurationSeconds => SecondsAt(Samples);
    public bool IsAtEnd(long? position) => position == Samples;
    public double SecondsAt(long sample) => (double)sample / Rate;

    public long SampleAt(double seconds)
    {
        if (!(seconds > 0)) return 0;
        if (seconds >= DurationSeconds) return Samples;
        double sample = Math.Round(seconds * Rate);
        return sample >= Samples ? Samples : (long)sample;
    }

    public bool SupportsHifi => !IsIq && Rate is 8_000_000 or 8_192_000 or 10_000_000;
    public bool SupportsVideo => !IsIq && Rate is 20_000_000 or 40_000_000;

    public RfPlaybackFile WithRateMsps(double value)
    {
        if (value is not (>= MinimumRateMsps and <= MaximumRateMsps)) return this;
        int rate = checked((int)Math.Round(value * 1_000_000));
        return rate == Rate ? this : this with { Rate = rate };
    }

    // Slider values are in seconds. At low rates valid sample counts can exceed
    // both TimeSpan's duration and the integer range for total seconds.
    public static string FormatPlaybackTime(double seconds) =>
        $"{(long)(seconds / 3600):00}:{(int)(seconds / 60 % 60):00}:{(int)(seconds % 60):00}.{(int)(seconds * 10 % 10)}";

    public string FormatSampleRange(long position, Func<string, string> label, IFormatProvider culture) =>
        string.Format(culture, label(IsIq ? "RfPlaybackIqPairs" : "RfPlaybackSamples"), position, Samples);

    public static string FormatPlaybackRange(double positionSeconds, double? durationSeconds) =>
        durationSeconds is { } duration
            ? $"{FormatPlaybackTime(positionSeconds)} / {FormatPlaybackTime(duration)}"
            : "--:--:--.- / --:--:--.-";

    public static RfPlaybackFile Open(string path, string? ffprobe) => Open(path, ffprobe, CancellationToken.None);

    public static RfPlaybackFile Open(string path, string? ffprobe, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (!Extensions.Contains(ext)) throw new InvalidDataException("Unsupported RF file format.");
        var match = Regex.Match(System.IO.Path.GetFileName(path), @"(\d+(?:\.\d+)?)msps", RegexOptions.RightToLeft | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        bool hifiName = Regex.IsMatch(System.IO.Path.GetFileNameWithoutExtension(path),
            @"(?:^|[_-])hifi(?:[_-]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var tuning = Regex.Match(System.IO.Path.GetFileName(path), @"RTL-(\d+)Hz", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        uint.TryParse(tuning.Groups[1].Value, out uint center);
        int namedRate = match.Success ? checked((int)Math.Round(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 1e6)) : 0;
        if (ext is ".s16" or ".raw" or ".cu8")
        {
            long bytes = new FileInfo(path).Length;
            if (bytes == 0 || bytes % 2 != 0) throw new InvalidDataException("Incomplete RF sample file.");
            return new(path, bytes / 2, namedRate > 0 ? namedRate : ext == ".cu8" ? DefaultRtlSampleRate : 40_000_000, ext == ".cu8", CenterFrequency: center, IsHifiRecording: hifiName);
        }

        using var json = Probe(path, ffprobe, stop);
        var streams = json.RootElement.GetProperty("streams");
        if (streams.GetArrayLength() == 0) throw new InvalidDataException("Missing RF stream.");
        var stream = streams[0];
        int channels = stream.GetProperty("channels").GetInt32();
        if (stream.GetProperty("codec_name").GetString() != "flac" || channels is not (1 or 2))
            throw new InvalidDataException("Expected mono RF or stereo I/Q FLAC.");
        int containerRate = int.Parse(stream.GetProperty("sample_rate").GetString()!, CultureInfo.InvariantCulture);
        var format = json.RootElement.GetProperty("format");
        string? Tag(string key)
        {
            foreach (var section in new[] { stream, format })
                if (section.TryGetProperty("tags", out var tags))
                    foreach (var prop in tags.EnumerateObject())
                        if (prop.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) return prop.Value.GetString();
            return null;
        }
        string? rateTag = Tag("RF_SAMPLE_RATE_HZ") ?? Tag("RF_SAMPLE_RATE");
        int rate = int.TryParse(rateTag, out int tagged) && tagged > 0 ? tagged :
            namedRate > 0 ? namedRate : containerRate * 1000;
        long samples;
        // MISRC FLAC can scale both STREAMINFO rate and duration_ts by 1000.
        // RF_TOTAL_SAMPLES retains the exact number of samples in the frames.
        if (!long.TryParse(Tag("RF_TOTAL_SAMPLES"), out samples) || samples <= 0)
        {
            if (stream.TryGetProperty("duration_ts", out var ticks) && stream.GetProperty("time_base").GetString() == $"1/{containerRate}")
                samples = ticks.GetInt64();
            else if (format.TryGetProperty("duration", out var duration))
                samples = checked((long)Math.Round(decimal.Parse(duration.GetString()!, CultureInfo.InvariantCulture) * containerRate));
        }
        if (samples <= 0 || rate <= 0) throw new InvalidDataException("Missing RF duration or sample rate.");
        if (uint.TryParse(Tag("SOURCE_CENTER_FREQUENCY"), out uint taggedCenter)) center = taggedCenter;
        string? source = Tag("RF_SOURCE");
        bool hifi = source is null ? hifiName : source.Equals("RTLSDR_HIFI", StringComparison.OrdinalIgnoreCase);
        return new(path, samples, rate, channels == 2, containerRate, center, hifi);
    }

    private static JsonDocument Probe(string path, string? ffprobe, CancellationToken stop)
    {
        using var probe = Start(ffprobe, ["-v", "error", "-select_streams", "a:0", "-show_streams", "-show_format", "-of", "json", path]);
        using var registration = stop.Register(() => Terminate(probe));
        try
        {
            var errors = probe.StandardError.ReadToEndAsync(stop);
            var output = probe.StandardOutput.ReadToEnd();
            probe.WaitForExit();
            stop.ThrowIfCancellationRequested();
            if (probe.ExitCode != 0) throw new IOException(errors.GetAwaiter().GetResult());
            return JsonDocument.Parse(output);
        }
        finally { Reap(probe); }
    }

    private static Process Start(string? executable, string[] args)
    {
        var info = new ProcessStartInfo(executable ?? throw new IOException("FFmpeg and FFprobe are required for RF FLAC playback."))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("Cannot start RF file reader.");
    }

    public void Play(long first, string? ffmpeg, Action<RfMeasurement> report, Action<byte[], int, long>? offer, CancellationToken stop) =>
        Read(first, Samples, ffmpeg, report, offer, paced: true, stop);

    public void ReadBlocks(long first, long end, string? ffmpeg, Action<byte[], int, long> offer, CancellationToken stop)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        ArgumentOutOfRangeException.ThrowIfLessThan(end, first);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, Samples);
        if (first < end) Read(first, end, ffmpeg, null, offer, paced: false, stop);
    }

    internal static int ReadBlockFrames(int rate) => Math.Clamp(rate / 50, 2, 262144) / 2;

    // A paused seek inspects just one consecutive FFT window without advancing the playhead.
    public RfMeasurement? ReadWindow(long first, string? ffmpeg, CancellationToken stop)
    {
        RfMeasurement? window = null;
        Read(first, first + Math.Min(4096, Samples - first), ffmpeg, m => window = m, null, paced: false, stop);
        return window;
    }

    private void Read(long first, long end, string? ffmpeg, Action<RfMeasurement>? report,
        Action<byte[], int, long>? offer, bool paced, CancellationToken stop)
    {
        if (first < 0 || first > Samples) throw new ArgumentOutOfRangeException(nameof(first));
        if (first == Samples) return;
        stop.ThrowIfCancellationRequested();
        using var process = ContainerRate == 0 ? null : Start(ffmpeg, ["-nostdin", "-v", "error", "-xerror", "-ss",
            ((decimal)first / ContainerRate).ToString("0.#########", CultureInfo.InvariantCulture), "-i", Path, "-map", "0:a:0",
            "-f", IsIq ? "u8" : "s16le", "pipe:1"]);
        var errors = process?.StandardError.ReadToEndAsync(stop);
        using var registration = stop.Register(() => Terminate(process));
        try
        {
            using Stream input = process?.StandardOutput.BaseStream ?? File.OpenRead(Path);
            if (process is null) input.Position = checked(first * 2);
            var a = new RfLevelWindow();
            var b = new RfLevelWindow();
            int framesPerBlock = ReadBlockFrames(Rate);
            var buffer = new byte[(int)Math.Min(framesPerBlock, end - first) * 2];
            var clock = Stopwatch.StartNew();
            var meterClock = new RfMeterClock();
            long pos = first;
            while (pos < end)
            {
                stop.ThrowIfCancellationRequested();
                int count = (int)Math.Min(buffer.Length / 2, end - pos) * 2;
                input.ReadExactly(buffer, 0, count);
                if (report != null)
                {
                    if (IsIq) { a.AddIq(buffer.AsSpan(0, count), 0); b.AddIq(buffer.AsSpan(0, count), 1); }
                    else a.AddDdd(MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, count)));
                }
                offer?.Invoke(buffer, count, pos);
                pos += count / 2;
                if (paced)
                {
                    int wait = (int)Math.Max(0, (pos - first) * 1000d / Rate - clock.Elapsed.TotalMilliseconds);
                    if (wait > 0 && stop.WaitHandle.WaitOne(wait)) stop.ThrowIfCancellationRequested();
                }
                if (pos == end || paced && meterClock.IsDue())
                {
                    report?.Invoke(new(pos, IsIq ? 128 : 512, a.Take(), IsIq ? b.Take() : null));
                }
            }
            if (process is not null && paced)
            {
                // Drain the pipe before waiting, including any container rounding at EOF.
                input.CopyTo(Stream.Null);
                process.WaitForExit();
                if (process.ExitCode != 0) throw new IOException(errors!.GetAwaiter().GetResult());
            }
        }
        catch (Exception) when (stop.IsCancellationRequested) { throw new OperationCanceledException(stop); }
        finally { Reap(process); }
    }

    private static void Terminate(Process? process)
    {
        if (process is null) return;
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
    }

    private static void Reap(Process? process)
    {
        if (process is null) return;
        Terminate(process);
        // Kill is asynchronous. Even an interrupted pipe read must release the file before a new reader opens.
        if (!process.WaitForExit(5000))
            throw new IOException("The RF file reader did not exit.");
    }
}
