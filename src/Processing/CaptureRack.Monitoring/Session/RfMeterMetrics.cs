namespace CaptureRack.App;

public static class RfFifoMetrics
{
    public static TelemetryMetric DroppedSamples(long? observed, bool limited, string label, IFormatProvider format)
    {
        var value = observed is null || (limited && observed == 0) ? "—" :
            (limited ? "≥" : "") + observed.Value.ToString("N0", format);
        return new("rf-fifo-lost", label, value, observed > 0 ? TelemetrySeverity.Danger :
            limited ? TelemetrySeverity.Caution : TelemetrySeverity.Normal);
    }
}

public static class RfMeterMetrics
{
    public static string SourceDot(bool ready, bool running, bool recording, bool recentlyClipped) =>
        recording ? "StudioRecBrush" : running ? (recentlyClipped ? "StudioCautionBrush" : "StudioSignalLockBrush")
            : ready ? "StudioInfoBrush" : "StudioTextMutedBrush";

    public static (string DotKey, string LabelKey, string SoftKey) StageBadge(bool recording, bool running, bool fileMode, bool loaded)
    {
        if (recording) return ("StudioRecBrush", "RfStatusRecording", "StudioRecSoftBrush");
        if (running) return ("StudioSignalLockBrush", fileMode ? "RfStatusPlaying" : "RfStatusPreviewing", "StudioSignalLockSoftBrush");
        if (fileMode && loaded) return ("StudioInfoBrush", "RfStatusPaused", "StudioInfoSoftBrush");
        return ("StudioTextMutedBrush", "Idle", "StudioNeutralPillBrush");
    }

    public static TelemetryMetric DecoderLock(bool? horizontal, bool? vertical, bool? color, bool? audio, Func<string, string> label)
    {
        var values = new List<string>(4);
        void Add(string name, bool? locked)
        {
            if (locked.HasValue) values.Add(name + (locked.Value ? " ✓" : " ×"));
        }
        Add("H", horizontal);
        Add("V", vertical);
        Add("C", color);
        Add("A", audio);
        return new("rf-locks", label("RfDecoderLock"), string.Join("  ", values),
            horizontal == false || vertical == false ? TelemetrySeverity.Caution : TelemetrySeverity.Normal,
            label("RfDecoderLockTooltip"));
    }

    public static List<TelemetryMetric> Format(int? rate, long? clips, bool newClips, Func<string, string> label, IFormatProvider culture) =>
    [
        new("rf-rate", label("RfMetricSampleRate"), rate.HasValue ? $"{(rate.Value / 1e6).ToString("G", culture)} MSPS" : "—"),
        new("rf-clips", label("RfMetricAdcClips"), clips?.ToString("N0", culture) ?? "—",
            newClips ? TelemetrySeverity.Caution : TelemetrySeverity.Normal)
    ];
}
