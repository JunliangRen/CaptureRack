namespace CaptureRack.QualityControl;

public enum QcSeverity { Success, Warning, Error }

public sealed record QcMessage(string Key, params object[] Arguments)
{
    public string Format(Func<string, string> localize, IFormatProvider culture) =>
        Arguments.Length == 0 ? localize(Key) : string.Format(culture, localize(Key), Arguments);
}

public sealed record QcOutcome(string TitleKey, QcSeverity Severity, QcMessage Detail, IReadOnlyList<QcMessage> Warnings)
{
    public static QcOutcome From(OfflineQcResult result, QcCaptureLog? capture = null)
    {
        if (result is OfflineQcResult.Media media)
        {
            var warnings = MediaWarnings(capture, media.Report);
            var (title, severity) = result.Status switch
            {
                QcStatus.Passed => ("QcPassed", warnings.Count == 0 ? QcSeverity.Success : QcSeverity.Warning),
                QcStatus.Cancelled => ("QcCancelled", QcSeverity.Warning),
                QcStatus.ToolsUnavailable => ("QcUnavailable", QcSeverity.Warning),
                _ => ("QcFailed", QcSeverity.Error)
            };
            return new(title, severity, MediaDetail(media.Report), warnings);
        }

        var (streamTitle, streamSeverity) = result switch
        {
            OfflineQcResult.Cancelled => ("QcCancelled", QcSeverity.Warning),
            OfflineQcResult.Dv { Report.Success: false } => ("DvCheckFailed", QcSeverity.Error),
            OfflineQcResult.Dv => ("DvCheckPassed", QcSeverity.Success),
            OfflineQcResult.TransportStream { Report.Success: false } => ("TsCheckFailed", QcSeverity.Error),
            OfflineQcResult.TransportStream { Report.Analysis.HasTransportWarnings: true } => ("TsCheckWarnings", QcSeverity.Warning),
            OfflineQcResult.TransportStream => ("TsCheckPassed", QcSeverity.Success),
            _ => throw new ArgumentOutOfRangeException(nameof(result))
        };
        return new(streamTitle, streamSeverity, new(streamTitle + "Detail"), []);
    }

    public static string FailureTitle(OfflineFileKind kind) => kind switch
    {
        OfflineFileKind.Media => "QcWriteFailed",
        OfflineFileKind.Dv => "DvCheckFailed",
        OfflineFileKind.TransportStream => "TsCheckFailed",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static QcMessage MediaDetail(QcResult report) => report.Status switch
    {
        QcStatus.Passed => new("QcDecoded", report.DecodedVideoFrames ?? 0, report.DecodedAudioSampleFrames ?? 0),
        QcStatus.Cancelled => new("QcCancelledDetail"),
        QcStatus.ToolsUnavailable => new("QcToolsDetail"),
        _ => new("QcLogDetail")
    };

    // The UI warnings use capture evidence when it exists and decoded counts for manual checks.
    // The engine report also contains diagnostics retained separately in the capture log.
    public static IReadOnlyList<QcMessage> MediaWarnings(QcCaptureLog? capture, QcResult? result)
    {
        List<QcMessage> warnings = [];
        if (capture?.Expected.VideoFrames == 0 || (capture is null && result is { DecodedVideoFrames: 0 }))
            warnings.Add(new("QcWarnNoVideo"));
        if (capture?.Expected.AudioSampleFrames == 0 || (capture is null && result is { DecodedAudioSampleFrames: 0 }))
            warnings.Add(new("QcWarnNoAudio"));
        if (capture?.CaptureError is { } captureError)
            warnings.Add(new("QcWarnCaptureEnded", captureError));
        if (capture is { InputModeChanged: true })
            warnings.Add(new("QcWarnInputModeChange"));
        if (capture is { VideoSignalLosses.Count: > 0 })
            warnings.Add(new("VideoLockSummary", capture.VideoSignalLossCount,
                capture.VideoSignalLossDuration.TotalSeconds));
        if (result is not null)
        {
            if (capture is { NoInputFrames: > 0 })
                warnings.Add(new("QcWarnNoInput", capture.NoInputFrames));
            if (capture is { UnreadableNoInputFrames: > 0 })
                warnings.Add(new("QcWarnUnreadableNoInput", capture.UnreadableNoInputFrames));
            if (capture is { MissingVideoFrames: > 0 })
                warnings.Add(new("QcWarnMissing", capture.MissingVideoFrames));
            if (capture?.Timing is { } videoTiming && videoTiming.VideoCorrections + videoTiming.VideoInvalidDurations > 0)
                warnings.Add(new("QcWarnVideoTiming", videoTiming.VideoCorrections, videoTiming.VideoInvalidDurations));
            if (capture?.Timing is { FirstAudioIssue: not null } audioTiming)
                warnings.Add(new("QcWarnAudioTiming", audioTiming.AudioDiscontinuities, audioTiming.MaximumAudioOffsetSamples));
            if (capture is { Timing: null, TimestampRegressions: > 0 })
                warnings.Add(new("QcWarnTimestamp", capture.TimestampRegressions));
            if (capture is { LeftClips: > 0 } or { RightClips: > 0 } ||
                capture?.ChannelClips?.Any(count => count > 0) == true)
                warnings.Add(new("QcWarnClipping"));
            if (result.VideoFramesWithoutFieldFlags > 0)
                warnings.Add(new("QcWarnFieldFlags", result.VideoFramesWithoutFieldFlags));
        }
        return warnings;
    }
}
