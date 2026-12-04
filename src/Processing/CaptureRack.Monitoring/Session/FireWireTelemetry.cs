using CaptureRack.App;

namespace CaptureRack.Monitoring.Session;

public static class FireWireTelemetry
{
    public static IReadOnlyList<TelemetryMetric> BuildTsTelemetry(
        long packets,
        long decodedFrames,
        long? continuityErrors,
        long syncErrors,
        double bitsPerSecond,
        long previewSkippedFrames,
        Func<string, string> localize,
        IFormatProvider formatProvider)
    {
        var skipped = Math.Max(0, previewSkippedFrames);
        var metrics = new List<TelemetryMetric>(5)
        {
            new("ts-packets", localize("TsMetricPackets"), packets.ToString("N0", formatProvider)),
            new("ts-decoded", localize("MetricValidFrames"), decodedFrames.ToString("N0", formatProvider))
        };
        if (bitsPerSecond > 0)
        {
            var mbps = bitsPerSecond / 1_000_000d;
            var rateText = mbps >= 1
                ? $"{mbps.ToString("0.##", formatProvider)} Mb/s"
                : $"{(bitsPerSecond / 1000d).ToString("N0", formatProvider)} kb/s";
            metrics.Add(new("ts-bitrate", localize("FwBitrateShort"), rateText));
        }
        if (syncErrors > 0)
        {
            metrics.Add(new("ts-sync", localize("TsMetricSync"), syncErrors.ToString("N0", formatProvider),
                TelemetrySeverity.Danger));
        }
        metrics.Add(new("ts-cc", localize("TsMetricContinuity"), continuityErrors?.ToString("N0", formatProvider) ?? "—",
            continuityErrors > 0 ? TelemetrySeverity.Danger : TelemetrySeverity.Normal));
        if (skipped > 0)
        {
            metrics.Add(new("ts-skipped", localize("MetricSkipped"), skipped.ToString("N0", formatProvider),
                TelemetrySeverity.Caution));
        }
        return metrics;
    }

    public static IReadOnlyList<TelemetryMetric> BuildDvTelemetry(
        long dvFrames,
        long decodedFrames,
        long invalidFrames,
        long discontinuities,
        long previewSkippedFrames,
        Func<string, string> localize,
        IFormatProvider formatProvider)
    {
        var skipped = Math.Max(0, previewSkippedFrames);
        var metrics = new List<TelemetryMetric>(4)
        {
            new("dv-frames", localize("DvInfoFrames"), dvFrames.ToString("N0", formatProvider)),
            new("dv-decoded", localize("MetricValidFrames"), decodedFrames.ToString("N0", formatProvider)),
            new("dv-invalid", localize("DvInfoInvalidFrames"), invalidFrames.ToString("N0", formatProvider),
                invalidFrames > 0 ? TelemetrySeverity.Danger : TelemetrySeverity.Normal)
        };
        if (discontinuities > 0)
        {
            metrics.Add(new("dv-disc", localize("DvInfoDiscontinuities"), discontinuities.ToString("N0", formatProvider),
                TelemetrySeverity.Caution));
        }
        if (skipped > 0 || discontinuities == 0)
        {
            metrics.Add(new("dv-skipped", localize("MetricSkipped"), skipped.ToString("N0", formatProvider),
                skipped > 0 ? TelemetrySeverity.Caution : TelemetrySeverity.Normal));
        }
        return metrics;
    }
}
