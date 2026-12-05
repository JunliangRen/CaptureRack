using CaptureRack.Monitoring.Rf;

namespace CaptureRack.SignalCapture;

public sealed class RfReceiverReadings(int sampleRate)
{
    private readonly Lock gate = new();
    private readonly RfFftAnalyzer fft = new();
    private RfMeasurement? pending, latest;
    public int SampleRate { get; } = sampleRate;

    internal void Report(RfMeasurement reading)
    {
        lock (gate)
        {
            latest = reading;
            pending = reading.IncludePeaksSince(pending);
        }
    }

    public RfMeasurement? Latest { get { lock (gate) return latest; } }

    public RfMeasurement? TakeMeasurement()
    {
        lock (gate)
        {
            var result = pending;
            pending = null;
            return result;
        }
    }

    public RfFftFrame? ReadSpectrum(RfMeasurement? fresh)
    {
        if (fresh != null) fft.Request(fresh.A.Trace, fresh.B?.Trace, fresh.FullScale, SampleRate);
        return fft.PeekLatest();
    }

    public RfFftFrame? ReadDisplaySpectrum()
    {
        if (Latest is { } m) fft.TryRequestLatest(m.A.Trace, m.B?.Trace, m.FullScale, SampleRate, RfFftAnalyzer.DisplayInterval);
        return fft.PeekLatest();
    }
}
