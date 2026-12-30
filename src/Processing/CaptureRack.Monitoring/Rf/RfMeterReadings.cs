using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Rf;

/// <summary>Hands receiver measurements from the capture callback to the studio meters.</summary>
public sealed class RfMeterReadings
{
    private readonly Lock gate = new();
    private RfMeasurement? latest, pending;

    public RfMeasurement? Latest { get { lock (gate) return latest; } }

    public void Report(RfMeasurement reading)
    {
        lock (gate)
        {
            latest = reading;
            pending = reading.IncludePeaksSince(pending);
        }
    }

    public RfMeasurement? TakeMeasurement()
    {
        lock (gate)
        {
            var result = pending;
            pending = null;
            return result;
        }
    }

    public void Clear()
    {
        lock (gate) latest = pending = null;
    }
}
