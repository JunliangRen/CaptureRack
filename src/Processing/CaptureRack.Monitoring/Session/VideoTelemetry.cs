namespace CaptureRack.App;

public static class VideoTelemetry
{
    public static TelemetryMetric[] IdleMetrics(Func<string, string> localize) =>
        [new("valid", localize("MetricValidFrames"), "—"), new("noinput", localize("MetricNoInput"), "—"),
         new("missing", localize("MetricMissing"), "—"), new("skipped", localize("MetricSkipped"), "—")];

    public static IReadOnlyList<TelemetryMetric> Format(long valid, long noInput, long missing, long skipped, long audio,
        Func<string, string> localize, IFormatProvider formatProvider)
    {
        skipped = Math.Max(0, skipped);
        var summary = string.Format(formatProvider, localize("CaptureCounts"), valid, noInput, audio, missing, skipped);

        return new TelemetryMetric[]
        {
            new("valid", localize("MetricValidFrames"), valid.ToString("N0", formatProvider),
                TelemetrySeverity.Normal, summary),
            new("noinput", localize("MetricNoInput"), noInput.ToString("N0", formatProvider),
                noInput > 0 ? TelemetrySeverity.Caution : TelemetrySeverity.Normal, summary),
            new("missing", localize("MetricMissing"), missing.ToString("N0", formatProvider),
                missing > 0 ? TelemetrySeverity.Danger : TelemetrySeverity.Normal, summary),
            new("skipped", localize("MetricSkipped"), skipped.ToString("N0", formatProvider),
                skipped > 0 ? TelemetrySeverity.Caution : TelemetrySeverity.Normal, summary)
        };
    }
}
