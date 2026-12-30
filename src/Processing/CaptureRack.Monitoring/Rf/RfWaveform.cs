using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Rf;

public static class RfWaveform
{
    /// <summary>Projects consecutive ADC or I/Q samples onto the 256 × 100 oscilloscope grid.</summary>
    public static IEnumerable<(int X, double Y)> Project(RfLevels levels, int fullScale)
    {
        int count = Math.Min(256, levels.Trace.Length);
        for (int i = 0; i < count; i++)
            yield return (i, 50 - 49d * levels.Trace[i] / fullScale);
    }
}

/// <summary>Tracks the last immutable input window drawn on one scope, independently of the meter.</summary>
public sealed class RfWaveformRefresh
{
    private RfMeasurement? displayed;
    private long nextPaint;

    public bool TryPaint(RfMeasurement window, long now, bool paced)
    {
        if (ReferenceEquals(window, displayed) || (paced && now < nextPaint)) return false;
        displayed = window;
        nextPaint = now + 33;
        return true;
    }

    public void Reset()
    {
        displayed = null;
        nextPaint = 0;
    }
}
