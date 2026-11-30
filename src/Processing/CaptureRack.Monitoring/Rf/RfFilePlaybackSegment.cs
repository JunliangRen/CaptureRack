using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Rf;

/// <summary>Tracks reported sample boundaries and carries cumulative clip counts across a pause.</summary>
public sealed class RfFilePlaybackSegment
{
    private readonly RfMeasurement? preceding;
    private readonly int rate;
    private readonly int historyLength;
    private RfMeasurement? trace;
    private long traceEnd;
    public long Position { get; private set; }
    public RfMeasurement? LastReport { get; private set; }
    public RfMeasurement? SpectrumWindow => trace is { A.Trace.Length: >= 4 } ? trace : null;

    // A seek or replay starts a new segment without a predecessor, even at the same position.
    public RfFilePlaybackSegment(long first, int sampleRate, RfFilePlaybackSegment? resume = null)
    {
        Position = first;
        rate = sampleRate;
        // At very low rates a paced read can contain fewer than four samples, the FFT minimum.
        // Keep about a second of contiguous spectrum input, with enough room for at least 16 samples.
        if (RfPlaybackFile.ReadBlockFrames(rate) < 4)
            historyLength = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, rate));
        if (resume?.Position != first || resume.rate != sampleRate) return;
        preceding = LastReport = resume.LastReport;
        trace = resume.trace;
        traceEnd = resume.traceEnd;
    }

    public RfMeasurement Report(RfMeasurement reading)
    {
        if (preceding is not null && (preceding.A.Clips != 0 || preceding.B is { Clips: > 0 }))
            reading = reading with
            {
                A = IncludePreviousClips(reading.A, preceding.A),
                B = reading.B is { } b && preceding.B is { } offset ? IncludePreviousClips(b, offset) : reading.B
            };
        if (historyLength > 0)
        {
            var previous = traceEnd == Position ? trace : null;
            trace = reading with
            {
                A = AppendTrace(reading.A, previous?.A),
                B = reading.B is { } q ? AppendTrace(q, previous?.B) : null
            };
            traceEnd = Position + reading.A.Trace.Length;
        }
        else if (reading.A.Trace.Length >= 4) trace = reading;
        Position = reading.Frames;
        LastReport = reading;
        return reading;
    }

    private RfLevels AppendTrace(RfLevels current, RfLevels? previous)
    {
        if (current.Trace.Length >= historyLength)
            return current.Trace.Length == historyLength ? current : current with { Trace = current.Trace[^historyLength..] };
        if (previous is null) return current;
        int keep = Math.Min(previous.Trace.Length, historyLength - current.Trace.Length);
        return current with { Trace = [.. previous.Trace.AsSpan(^keep), .. current.Trace] };
    }

    public RfFftFrame? ComputeFinalSpectrum() => SpectrumWindow is { } window
        ? RfFftAnalyzer.Compute(window.A.Trace, window.B?.Trace ?? [], window.FullScale, rate)
        : null;

    private static RfLevels IncludePreviousClips(RfLevels levels, RfLevels offset) => levels with
    {
        Clips = levels.Clips + offset.Clips,
        PositiveClips = levels.PositiveClips + offset.PositiveClips,
        NegativeClips = levels.NegativeClips + offset.NegativeClips
    };
}
