using CaptureRack.Monitoring.Rf;

namespace CaptureRack.SignalCapture;

public sealed class RfReceiverReadings(int sampleRate)
{
    private readonly RfMeterReadings meter = new();
    private readonly RfFftAnalyzer fft = new();
    public int SampleRate { get; } = sampleRate;

    internal void Report(RfMeasurement reading) => meter.Report(reading);
    public RfMeasurement? Latest => meter.Latest;
    public RfMeasurement? TakeMeasurement() => meter.TakeMeasurement();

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
