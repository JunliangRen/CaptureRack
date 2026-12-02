namespace CaptureRack.SignalCapture;

public readonly record struct RfFifoPresentation(string Reading, double? Percent)
{
    public static RfFifoPresentation From(RfMeasurement measurement, Func<string, string> localize, IFormatProvider culture)
    {
        var lines = new List<string>();
        double? percent = null;
        if (measurement.Fifo is { DepthWords: > 0 } fifo)
        {
            percent = 100d * fifo.UsedWords / fifo.DepthWords;
            string limit = fifo.CoverageLimited || measurement.FifoDisabled ? "≥" : "";
            lines.Add(string.Format(culture, localize("RfFifoLevels"), fifo.UsedWords, fifo.DepthWords,
                fifo.RunPeakWords, 100d * fifo.RunPeakWords / fifo.DepthWords, limit, fifo.NearFullSamples));
        }
        if (measurement.LegacyMarkerState is { } state) lines.Add(localize("RfMarker" + state));
        if (measurement.FifoDisabled) lines.Add(localize("RfFifoStopped"));
        return new(string.Join(Environment.NewLine, lines), percent);
    }
}
