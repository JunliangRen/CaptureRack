namespace CaptureRack.App;

public readonly record struct CameraPreviewCounters(long Received, long Decoded, long Unreadable,
    long ReplacedBeforeDecode, long? RejectedPackets);

public static class CameraTelemetry
{
    public static string? PreviewHint(bool capturing, long decodedFrames, long unreadableFrames, bool mpeg2RecordOnly = false)
    {
        if (!capturing) return null;
        if (mpeg2RecordOnly) return "DsMpeg2RecordOnly";
        return decodedFrames == 0 && unreadableFrames > 0 ? "DsPreviewUnreadable" : "DsWaitingForFrames";
    }

    public static TelemetryMetric SequenceGaps(CaptureRack.Core.VideoSequenceStats? sequence,
        Func<string, string> localize, IFormatProvider formatProvider)
    {
        long? missing = sequence?.MissingFrames;
        var severity = missing > 0 ? TelemetrySeverity.Danger :
            sequence is { RepeatedNumbers: > 0 } or { BackwardJumps: > 0 } ? TelemetrySeverity.Caution : TelemetrySeverity.Normal;
        return new("camera-sequence-gaps", localize("CameraSequenceGaps"), missing?.ToString("N0", formatProvider) ?? "—", severity);
    }

    public static TelemetryMetric[] IdleMetrics(Func<string, string> localize) =>
        [new("ds-received", localize("DsVideo"), "—"), new("ds-decoded", localize("MetricValidFrames"), "—"),
         new("ds-skipped", localize("MetricSkipped"), "—"), new("ds-record-rejected", localize("DsRecordRejected"), "—")];

    // A retained diagnostic report is not a live source. Until negotiation, even zero is unknown.
    public static IReadOnlyList<TelemetryMetric> ForPreview(CameraPreviewCounters? preview, long displaySkips,
        Func<string, string> localize, IFormatProvider formatProvider, TelemetryMetric? inputMetric = null)
    {
        if (preview is not { } current) return IdleMetrics(localize);
        var metrics = BuildLiveTelemetry(current.Received, current.Decoded, current.Unreadable,
            current.ReplacedBeforeDecode + displaySkips, localize, formatProvider, current.RejectedPackets);
        return inputMetric == null ? metrics : [.. metrics, inputMetric];
    }

    public static IReadOnlyList<TelemetryMetric> BuildLiveTelemetry(
        long received,
        long decoded,
        long unreadable,
        long previewSkippedFrames,
        Func<string, string> localize,
        IFormatProvider formatProvider, long? rejectedPackets = null)
    {
        var skipped = Math.Max(0, previewSkippedFrames);
        var metrics = new List<TelemetryMetric>(4)
        {
            new("ds-received", localize("DsVideo"), received.ToString("N0", formatProvider)),
            new("ds-decoded", localize("MetricValidFrames"), decoded.ToString("N0", formatProvider))
        };
        if (unreadable > 0)
        {
            metrics.Add(new("ds-unreadable", localize("DsMetricUnreadable"), unreadable.ToString("N0", formatProvider),
                TelemetrySeverity.Danger));
        }
        metrics.Add(new("ds-skipped", localize("MetricSkipped"), skipped.ToString("N0", formatProvider),
            skipped > 0 ? TelemetrySeverity.Caution : TelemetrySeverity.Normal));
        metrics.Add(new("ds-record-rejected", localize("DsRecordRejected"), rejectedPackets?.ToString("N0", formatProvider) ?? "—",
            rejectedPackets > 0 ? TelemetrySeverity.Danger : TelemetrySeverity.Normal));
        return metrics;
    }
}
