using System.Diagnostics;

namespace CaptureRack.SignalCapture;

public sealed record RfLevels(int Min, int Max, double Rms, long Clips, int[] Trace, long PositiveClips = 0, long NegativeClips = 0)
{
    public double PositiveShortPeak { get; init; }
    public double NegativeShortPeak { get; init; }
}
public sealed record RfMeasurement(long Frames, int FullScale, RfLevels A, RfLevels? B, FifoReading? Fifo = null, bool FifoDisabled = false, string? LegacyMarkerState = null)
{
    public long CountClips() => A.Clips + (B?.Clips ?? 0);

    // Keep the latest short-window fill, FFT trace and cumulative rail counts, but hold every
    // true peak reported since the UI last painted the meter.
    public RfMeasurement IncludePeaksSince(RfMeasurement? previous)
    {
        if (previous is null) return this;
        static RfLevels Merge(RfLevels current, RfLevels prior) =>
            current.Min <= prior.Min && current.Max >= prior.Max ? current :
            current with { Min = Math.Min(current.Min, prior.Min), Max = Math.Max(current.Max, prior.Max) };
        return this with { A = Merge(A, previous.A), B = B is { } b && previous.B is { } oldB ? Merge(b, oldB) : B };
    }
}

public sealed record FifoReading(DateTimeOffset TimeUtc, byte Latch, byte Status, int UsedWords, int PeakWords,
    int LifetimePeakWords, int OverflowEvents, int DroppedWords, int PacketsRead, int NearFullUnits,
    int DepthWords, int PacketWords, int NearFullWords, int RunPeakWords, long TotalNearFullUnits, bool CoverageLimited)
{
    public long? ObservedDroppedSamples { get; init; }
    public long NearFullSamples => TotalNearFullUnits * 256;
}

// Keep report deadlines on a fixed clock even when a USB block arrives after its deadline.
internal sealed class RfMeterClock
{
    internal const int ReportsPerSecond = 120;
    private static readonly long Interval = (long)Math.Round(Stopwatch.Frequency / (double)ReportsPerSecond);
    private long next;

    public RfMeterClock() : this(Stopwatch.GetTimestamp()) { }
    internal RfMeterClock(long start) => next = start + Interval;

    public bool IsDue() => IsDue(Stopwatch.GetTimestamp());

    internal bool IsDue(long now)
    {
        if (now < next) return false;
        next += (1 + (now - next) / Interval) * Interval;
        return true;
    }
}

internal sealed class RfLevelWindow
{
    private int min = int.MaxValue, max = int.MinValue;
    private const int PeakWindowSamples = 1024;
    private int windowSize, windowMin = int.MaxValue, windowMax = int.MinValue;
    private long weightedPositivePeak, weightedNegativePeak;
    private long squares, positiveClips, negativeClips;
    private readonly int[] trace = new int[4096];
    private int traceCount;
    public long PositiveClips => positiveClips;
    public long NegativeClips => negativeClips;
    public long Count { get; private set; }

    private void Add(int value, int scale)
    {
        windowMin = Math.Min(windowMin, value);
        windowMax = Math.Max(windowMax, value);
        if (++windowSize == PeakWindowSamples) FinishPeakWindow();
        int power = value * value;
        squares += power;
        if (value == -scale) negativeClips++;
        if (value == scale - 1) positiveClips++;
    }
    private void FinishPeakWindow()
    {
        if (windowSize == 0) return;
        min = Math.Min(min, windowMin);
        max = Math.Max(max, windowMax);
        // Weight a partial final window by its duration, including at end of file.
        weightedPositivePeak += windowSize * Math.Max(0, windowMax);
        weightedNegativePeak += windowSize * Math.Max(0, -windowMin);
        windowSize = 0;
        windowMin = int.MaxValue;
        windowMax = int.MinValue;
    }

    public void AddIq(ReadOnlySpan<byte> data, int ch)
    {
        for (int i = ch; i < data.Length; i += 2) Add(data[i] - 128, 128);
        Count += data.Length / 2;
        int take = Math.Min(trace.Length - traceCount, data.Length / 2);
        for (int i = 0; i < take; i++) trace[traceCount++] = data[i * 2 + ch] - 128;
    }
    public void AddDdd(ReadOnlySpan<short> data)
    {
        foreach (var sample in data) Add(sample >> 6, 512);
        Count += data.Length;
        int take = Math.Min(trace.Length - traceCount, data.Length);
        for (int i = 0; i < take; i++) trace[traceCount++] = data[i] >> 6;
    }
    public RfLevels Take()
    {
        FinishPeakWindow();
        var result = new RfLevels(min, max, Math.Sqrt((double)squares / Count), positiveClips + negativeClips, trace[..traceCount], positiveClips, negativeClips)
        {
            PositiveShortPeak = (double)weightedPositivePeak / Count,
            NegativeShortPeak = (double)weightedNegativePeak / Count
        };
        traceCount = 0;
        min = int.MaxValue;
        max = int.MinValue;
        weightedNegativePeak = weightedPositivePeak = squares = Count = 0;
        return result;
    }
}
