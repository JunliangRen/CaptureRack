namespace CaptureRack.Camera;

// Seconds per frame. Keep NTSC intervals exact through enumeration and selection.
public readonly record struct FrameInterval : IComparable<FrameInterval>
{
    public uint Numerator { get; }
    public uint Denominator { get; }
    public double FramesPerSecond => (double)Denominator / Numerator;

    [System.Text.Json.Serialization.JsonConstructor]
    public FrameInterval(uint numerator, uint denominator)
    {
        ArgumentOutOfRangeException.ThrowIfZero(numerator);
        ArgumentOutOfRangeException.ThrowIfZero(denominator);
        var a = numerator;
        var b = denominator;
        while (b != 0) (a, b) = (b, a % b);
        Numerator = numerator / a;
        Denominator = denominator / a;
    }

    public int CompareTo(FrameInterval other) =>
        ((ulong)Numerator * other.Denominator).CompareTo((ulong)other.Numerator * Denominator);
}

public sealed record FrameIntervalRange(FrameInterval Minimum, FrameInterval Maximum, FrameInterval? Step = null)
{
    public bool Contains(FrameInterval value)
    {
        if (value.Numerator == 0 || Minimum.Numerator == 0 || Maximum.Numerator == 0 ||
            value.CompareTo(Minimum) < 0 || value.CompareTo(Maximum) > 0) return false;
        if (Step is not { } step) return true;
        if (step.Numerator == 0) return false;
        // (value - minimum) / step must be a whole number. Three uint factors fit in UInt128.
        var delta = (ulong)value.Numerator * Minimum.Denominator - (ulong)Minimum.Numerator * value.Denominator;
        return (UInt128)delta * step.Denominator % ((UInt128)value.Denominator * Minimum.Denominator * step.Numerator) == 0;
    }
}

public readonly record struct CameraSize(uint Width, uint Height);
public sealed record CameraSizeRange(CameraSize Minimum, CameraSize Maximum, CameraSize Step)
{
    public bool Contains(CameraSize value) =>
        Within(value.Width, Minimum.Width, Maximum.Width, Step.Width) &&
        Within(value.Height, Minimum.Height, Maximum.Height, Step.Height);

    private static bool Within(uint value, uint minimum, uint maximum, uint step) =>
        minimum > 0 && value >= minimum && value <= maximum && (minimum == maximum || step > 0 && (value - minimum) % step == 0);
}

internal static class CameraModePresets
{
    private static readonly CameraSize[] CommonSizes =
        [new(320, 240), new(640, 480), new(720, 480), new(720, 576), new(1280, 720), new(1920, 1080), new(3840, 2160)];

    private static readonly FrameInterval[] CommonIntervals =
        [new(1, 15), new(1001, 24000), new(1, 24), new(1, 25), new(1001, 30000), new(1, 30), new(1, 50), new(1001, 60000), new(1, 60)];

    internal static IEnumerable<CameraSize> Sizes(CameraSizeRange range, CameraSize? current)
    {
        if (current is { } selected && range.Contains(selected)) yield return selected;
        yield return range.Minimum;
        if (range.Minimum == range.Maximum) yield break;
        foreach (var size in CommonSizes)
            if (range.Contains(size)) yield return size;
        if (range.Contains(range.Maximum)) yield return range.Maximum;
    }

    internal static IEnumerable<FrameInterval> Intervals(FrameIntervalRange range, FrameInterval? current)
    {
        if (current is { } selected && range.Contains(selected)) yield return selected;
        yield return range.Minimum;
        if (range.Minimum == range.Maximum) yield break;
        foreach (var interval in CommonIntervals)
            if (range.Contains(interval)) yield return interval;
        if (range.Contains(range.Maximum)) yield return range.Maximum;
    }
}
