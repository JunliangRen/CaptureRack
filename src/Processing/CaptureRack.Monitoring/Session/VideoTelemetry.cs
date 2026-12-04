using CaptureRack.DeckLink;

namespace CaptureRack.App;

public static class VideoTelemetry
{
    public static string SourceDot(bool ready, bool running, VideoSignal signal) => (running, signal) switch
    {
        (true, VideoSignal.Present) => "StudioSignalLockBrush",
        (true, VideoSignal.NoInput) => "StudioCautionBrush",
        _ => ready ? "StudioInfoBrush" : "StudioTextMutedBrush"
    };

    public static VideoSignal MediaSignal(bool hasInput, bool waitingForFireWirePicture) =>
        hasInput && !waitingForFireWirePicture ? VideoSignal.Present : VideoSignal.Unknown;

    public static (string DotKey, string LabelKey, string SoftKey) StageBadge(bool active, VideoSignal signal)
    {
        if (!active) return ("StudioTextMutedBrush", "Idle", "StudioNeutralPillBrush");
        return signal switch
        {
            VideoSignal.Present => ("StudioSignalLockBrush", "VideoLocked", "StudioSignalLockSoftBrush"),
            VideoSignal.NoInput => ("StudioCautionBrush", "VideoUnlocked", "StudioCautionSoftBrush"),
            _ => ("StudioInfoBrush", "WaitingFrames", "StudioNeutralPillBrush")
        };
    }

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
