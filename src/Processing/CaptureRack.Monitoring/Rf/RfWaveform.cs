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
