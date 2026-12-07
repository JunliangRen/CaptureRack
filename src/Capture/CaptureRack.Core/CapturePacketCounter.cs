namespace CaptureRack.Core;

public sealed record CapturePacketInfo(int Bytes, TimeSpan? Start, TimeSpan? End, bool Discontinuity)
{
    public static CapturePacketInfo From(CaptureSample sample, int? bufferBytes = null) =>
        new(bufferBytes ?? sample.Bytes.Length, sample.StartTime, sample.EndTime, sample.Discontinuity);
}

public sealed record CapturePacketStatistics(long Samples, long Bytes, long TimestampedSamples,
    long DiscontinuitiesAfterFirst, long TimestampRegressions, long? FirstStart100ns, long? LastStart100ns, long? LastEnd100ns,
    int? MinSampleBytes, int? MaxSampleBytes, CapturePacketInfo? First);

public sealed class CapturePacketCounter
{
    public static TimeSpan InspectionDuration => TimeSpan.FromSeconds(2);

    private readonly System.Threading.Lock gate = new();
    private CapturePacketInfo? first;
    private long samples, bytes, timestamped, discontinuities, regressions;
    private long? firstStart, lastStart, lastEnd;
    private int? minSize, maxSize;

    public bool Receive(CaptureSample sample, int? bufferBytes = null)
    {
        var length = bufferBytes ?? sample.Bytes.Length;
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        lock (gate)
        {
            if (samples != 0 && sample.Discontinuity)
                discontinuities++;
            samples++;
            first ??= CapturePacketInfo.From(sample, length);
            bytes += length;
            minSize = Math.Min(minSize ?? length, length);
            maxSize = Math.Max(maxSize ?? length, length);
            if (sample.StartTime is { } startTime)
            {
                timestamped++;
                if (startTime.Ticks < lastStart)
                    regressions++;
                firstStart ??= startTime.Ticks;
                lastStart = startTime.Ticks;
                lastEnd = sample.EndTime?.Ticks;
            }
        }
        return true;
    }

    public CapturePacketStatistics Snapshot()
    {
        lock (gate)
            return new(samples, bytes, timestamped, discontinuities, regressions, firstStart, lastStart, lastEnd, minSize, maxSize, first);
    }
}
