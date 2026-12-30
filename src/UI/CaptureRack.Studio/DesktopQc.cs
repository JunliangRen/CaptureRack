using CaptureRack.QualityControl;
using CaptureRack.SignalCapture;

namespace CaptureRack.App;

public enum QcEntryKind { Mov, TransportStream, Dv, RfRamp, Recording, RfRecording }

internal sealed class StudioRfHistory
{
    private readonly HashSet<Guid> pending = [];
    internal int PendingCount => pending.Count;

    internal QcSessionHistoryEntry Update(RfClipEntry clip, Func<string, string> localize, IFormatProvider culture)
    {
        if (clip.Stage is RfClipStage.Queued or RfClipStage.Verifying) pending.Add(clip.Id);
        else pending.Remove(clip.Id);
        var entry = QcSessionHistoryEntry.ForRfClip(clip);
        return clip.RampFileSamples.HasValue ? entry.Relocalize(localize, culture) : entry;
    }
}

public sealed record QcSessionHistoryEntry(
    Guid Id,
    string FilePath,
    string FileName,
    QcEntryKind Kind,
    DateTimeOffset CheckedAt,
    string TitleKey,
    string Summary,
    TelemetrySeverity Severity,
    IReadOnlyList<string> Warnings,
    string? SummaryKey = null,
    QcStage? LastStage = null,
    QcResult? MovResult = null,
    QcCaptureLog? CaptureLog = null,
    TsFileReport? TsReport = null,
    DvFileReport? DvReport = null,
    long? RfSampleCount = null)
{
    public RfClipReport? RfReport { get; init; }
    internal string? RecordingReportError { get; init; }

    internal static QcEntryKind KindFor(OfflineFileKind kind) => kind switch
    {
        OfflineFileKind.Media => QcEntryKind.Mov,
        OfflineFileKind.Dv => QcEntryKind.Dv,
        OfflineFileKind.TransportStream => QcEntryKind.TransportStream,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static QcSessionHistoryEntry ForRecording(Guid id, string path, string titleKey, string summary, TelemetrySeverity severity) =>
        new(id, path, Path.GetFileName(path), QcEntryKind.Recording, DateTimeOffset.UtcNow, titleKey, summary, severity, []);

    internal static QcSessionHistoryEntry ForRfClip(RfClipEntry clip)
    {
        bool ramp = clip.RampFileSamples.HasValue;
        var (key, severity) = clip.Stage switch
        {
            RfClipStage.Failed when ramp => ("QcFailed", TelemetrySeverity.Danger),
            RfClipStage.Saved when ramp => ("QcPassed", TelemetrySeverity.Normal),
            RfClipStage.Failed => ("RecordingFailed", TelemetrySeverity.Danger),
            RfClipStage.Saved => ("ClipSaved", TelemetrySeverity.Normal),
            RfClipStage.Opening => ("StartingRecording", TelemetrySeverity.Info),
            RfClipStage.Queued => ("RfQcQueued", TelemetrySeverity.Info),
            RfClipStage.Verifying => ("RfVerifyRamp", TelemetrySeverity.Info),
            RfClipStage.Finalizing => ("DsRecordFinalizing", TelemetrySeverity.Info),
            _ => ("RecordingActive", TelemetrySeverity.Info)
        };
        var row = ForRecording(clip.Id, clip.Path, key, clip.Status, severity);
        if (ramp)
        {
            var path = clip.Path.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
                ? clip.Path[..^".partial".Length] : clip.Path;
            return row with
            {
                CheckedAt = clip.StartedAt,
                FileName = Path.GetFileName(path),
                FilePath = clip.Stage == RfClipStage.Saved ? path : path + ".partial",
                Kind = QcEntryKind.RfRamp,
                RfSampleCount = clip.RampFileSamples,
                RfReport = clip.Report
            };
        }
        return row with
        {
            CheckedAt = clip.StartedAt,
            Kind = clip.Report is null ? QcEntryKind.Recording : QcEntryKind.RfRecording,
            RfReport = clip.Report
        };
    }

    internal static QcSessionHistoryEntry FromFailure(string path, OfflineFileKind kind, Exception failure,
        QcCaptureLog? capture, QcStage? stage, Func<string, string> localize, IFormatProvider culture) =>
        new(Guid.NewGuid(), path, Path.GetFileName(path), KindFor(kind), DateTimeOffset.UtcNow,
            QcOutcome.FailureTitle(kind), failure.Message, TelemetrySeverity.Danger,
            kind == OfflineFileKind.Media ? QcWarningFormatter.BuildMovWarnings(capture, null, localize, culture) : [],
            LastStage: stage, CaptureLog: capture);

    internal static QcSessionHistoryEntry FromResult(string path, QcEntryKind kind, OfflineQcResult result,
        QcCaptureLog? capture, QcStage? stage, Func<string, string> localize, IFormatProvider culture, QcOutcome? outcome = null)
        => new QcSessionHistoryEntry(Guid.NewGuid(), path, Path.GetFileName(path), kind, DateTimeOffset.UtcNow,
            "", "", TelemetrySeverity.Info, [], LastStage: stage, CaptureLog: capture).WithResult(kind, result, localize, culture, outcome);

    internal (string Soft, string Solid, string Glyph) ResultStyle => Studio.StudioNoticeStyle.For(Severity);

    internal string ResultLabel(Func<string, string> localize, IFormatProvider culture) => Warnings.Count switch
    {
        0 => localize(TitleKey),
        1 => localize("QcOneWarning"),
        _ => string.Format(culture, localize("QcWarningCount"), Warnings.Count)
    };

    internal QcStatus? MediaCheckStatus => MovResult?.Status ?? (TitleKey == "QcFailed" ? QcStatus.Failed : null);

    internal static QcSessionHistoryEntry ForPublishedRecording(string path, QcCaptureLog? capture, QcSessionHistoryEntry? active = null) =>
        new(active?.Id ?? Guid.NewGuid(), path, Path.GetFileName(path),
            OfflineFileQc.Identify(path) is { } kind ? KindFor(kind) : QcEntryKind.Recording,
            active?.CheckedAt ?? DateTimeOffset.UtcNow, "ClipQcQueued", capture?.CaptureError ?? "", TelemetrySeverity.Info, [], CaptureLog: capture);

    internal QcSessionHistoryEntry WithQcFailure(Exception failure) =>
        this with
        {
            TitleKey = "QcFailed",
            Summary = RecordingReportError == null ? failure.Message : RecordingReportError + Environment.NewLine + failure.Message,
            Severity = TelemetrySeverity.Danger
        };

    internal QcSessionHistoryEntry WithResult(QcEntryKind kind, OfflineQcResult result, Func<string, string> localize,
        IFormatProvider culture, QcOutcome? outcome = null)
    {
        outcome = IncludeReportWarning(outcome ?? QcOutcome.From(result, CaptureLog));
        var severity = outcome.Severity switch
        {
            QcSeverity.Success => TelemetrySeverity.Normal,
            QcSeverity.Warning => TelemetrySeverity.Caution,
            _ => TelemetrySeverity.Danger
        };
        return new(Id, FilePath, FileName, kind, CheckedAt, outcome.TitleKey,
            outcome.Detail.Format(localize, culture), severity,
            outcome.Warnings.Select(w => w.Format(localize, culture)).ToArray(),
            kind == QcEntryKind.Mov ? null : outcome.Detail.Key, LastStage, (result as OfflineQcResult.Media)?.Report,
            CaptureLog, (result as OfflineQcResult.TransportStream)?.Report, (result as OfflineQcResult.Dv)?.Report)
        { RecordingReportError = RecordingReportError };
    }

    private QcOutcome IncludeReportWarning(QcOutcome outcome)
    {
        if (RecordingReportError == null) return outcome;
        QcMessage[] warnings = [new("DsReportWriteFailed", FilePath, RecordingReportError), .. outcome.Warnings];
        return outcome with
        {
            Severity = outcome.Severity == QcSeverity.Success ? QcSeverity.Warning : outcome.Severity,
            Warnings = warnings
        };
    }

    internal QcSessionHistoryEntry Relocalize(Func<string, string> localize, IFormatProvider culture)
    {
        OfflineQcResult? result = MovResult is not null ? new OfflineQcResult.Media(MovResult) :
            TsReport is not null ? new OfflineQcResult.TransportStream(TsReport) :
            DvReport is not null ? new OfflineQcResult.Dv(DvReport) : null;
        if (result is not null)
        {
            var outcome = IncludeReportWarning(QcOutcome.From(result, CaptureLog));
            return this with
            {
                Summary = outcome.Detail.Format(localize, culture),
                Warnings = outcome.Warnings.Select(warning => warning.Format(localize, culture)).ToArray()
            };
        }
        if (RfSampleCount is { } samples && TitleKey != "QcFailed")
            return this with { Summary = string.Format(culture, localize("RfQcSamples"), samples) };
        if (SummaryKey is not null) return this with { Summary = localize(SummaryKey) };
        return Kind == QcEntryKind.Mov
            ? this with { Warnings = QcWarningFormatter.BuildMovWarnings(CaptureLog, null, localize, culture) } : this;
    }

    internal QcReportFiles ReportFiles => new(FilePath, MovResult)
    {
        RfSourceReport = RfReport?.SourceReportPath,
        IgnoreRecordingReport = RecordingReportError != null
    };
}

// WinUI keeps the dispatcher alive through shutdown. Uno can block it on close,
// so it supplies EnqueueOnWorker and posts presentation separately.
internal sealed class StudioRecordingQc(Action<Action> present, Action<QcSessionHistoryEntry> publish,
    Func<string, string> localize, Func<IFormatProvider> currentCulture, Func<string, Func<Task>, Task> enqueue)
{
    internal QcSessionHistoryEntry Started(string target)
    {
        var row = QcSessionHistoryEntry.ForRecording(Guid.NewGuid(), target, "RecordingActive", "", TelemetrySeverity.Info);
        Show(row);
        return row;
    }

    internal void Failed(QcSessionHistoryEntry active, Exception error, string? retainedPath)
    {
        var path = retainedPath ?? active.FilePath;
        Show(active with
        {
            FilePath = path,
            FileName = Path.GetFileName(path),
            TitleKey = "RecordingFailed",
            Summary = error.Message,
            Severity = TelemetrySeverity.Danger
        });
    }

    private void Show(QcSessionHistoryEntry row) => Present(() => publish(row));

    private void Present(Action update)
    {
        // Shutdown may dispose the dispatcher before the last clip is saved.
        // Losing a UI notification must not cancel the file check or its report.
        try { present(update); }
        catch (ObjectDisposedException) { }
    }

    internal async Task PublishedAsync(string path, QcCaptureLog? capture, QcSessionHistoryEntry? active = null,
        string? reportError = null)
    {
        var row = QcSessionHistoryEntry.ForPublishedRecording(path, capture, active) with { RecordingReportError = reportError };
        // Reserve the report names before exposing the row. A fast worker must not
        // post "checking" before "queued", even when the dispatcher is busy.
        var announced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var check = enqueue(path, async () =>
            {
                await announced.Task;
                await CheckAsync(row);
            });
            try { Show(row); }
            finally { announced.SetResult(); }
            await check;
        }
        catch (Exception error)
        {
            Show(row.WithQcFailure(error));
        }
    }

    private async Task CheckAsync(QcSessionHistoryEntry clip)
    {
        OfflineQcResult result;
        try
        {
            Show(clip with { TitleKey = "QcChecking" });
            var check = new OfflineFileQc(clip.FilePath) { RecordingReportError = clip.RecordingReportError };
            result = await check.RunAfterRecordingAsync(clip.CaptureLog);
        }
        catch (Exception error)
        {
            Show(clip.WithQcFailure(error));
            return;
        }
        Present(() =>
        {
            QcSessionHistoryEntry row;
            try { row = clip.WithResult(clip.Kind, result, localize, currentCulture()); }
            catch (Exception error) { row = clip.WithQcFailure(error); }
            publish(row);
        });
    }
}

public static class QcWarningFormatter
{
    public static IReadOnlyList<string> BuildMovWarnings(
        QcCaptureLog? capture,
        QcResult? result,
        Func<string, string> localize,
        IFormatProvider formatProvider) =>
        QcOutcome.MediaWarnings(capture, result).Select(warning => warning.Format(localize, formatProvider)).ToArray();
}

public sealed class QcSessionHistory(int maxEntries = 30)
{
    private readonly QcHistory<QcSessionHistoryEntry> history = new(entry => entry.Id, maxEntries);

    public IReadOnlyList<QcSessionHistoryEntry> Entries => history.Entries;
    internal QcSessionHistoryEntry? Latest => Entries.Count == 0 ? null : Entries[0];
    public void Record(QcSessionHistoryEntry entry) => history.Record(entry);
    public void TransformAll(Func<QcSessionHistoryEntry, QcSessionHistoryEntry> transform) => history.TransformAll(transform);
    public QcSessionHistoryEntry? Find(Guid id) => history.Find(id);
    public bool RecordBackground(QcSessionHistoryEntry entry, Guid? selection, bool foregroundBusy)
    {
        Record(entry);
        return !foregroundBusy && (selection is null || selection == entry.Id);
    }

    public void Clear() => history.Clear();
}

internal readonly record struct StudioQcActivity(string? ForegroundKey, int MediaPending, int RampsPending, bool CancellationRequested = false)
{
    internal static StudioQcActivity From(string key, CancellationTokenSource? foreground, int media, int ramps) =>
        new(foreground is null ? null : key, media, ramps, foreground?.IsCancellationRequested == true);

    internal bool CanCancel => ForegroundKey is not null && !CancellationRequested;
    internal bool IsActive => ForegroundKey is not null || MediaPending + RampsPending > 0;

    internal string Caption(Func<string, string> label, IFormatProvider culture)
    {
        if (ForegroundKey is not null) return label(ForegroundKey);
        if (!IsActive) return "";
        return string.Format(culture, label(MediaPending > 0 ? "ClipQcQueueRunning" : "RfQcQueueRunning"),
            MediaPending + RampsPending);
    }

    internal static string FileStage(OfflineFileKind kind, QcStage? stage = null) => kind switch
    {
        OfflineFileKind.Media => stage.HasValue ? $"Qc{stage}" : "QcStarting",
        OfflineFileKind.Dv => "DvChecking",
        OfflineFileKind.TransportStream => "TsChecking",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

public static class QcPresentationHelper
{
    public static string OpenMediaLabelKey(string? filePath)
    {
        var ext = string.IsNullOrWhiteSpace(filePath) ? "" : Path.GetExtension(filePath);
        return ext.ToLowerInvariant() switch
        {
            ".mp4" => "OpenRecordedMp4",
            ".mkv" => "OpenRecordedMkv",
            ".ts" or ".ts192" or ".m2t" => "OpenRecordedTs",
            ".dv" => "OpenRecordedDv",
            _ => "OpenRecordedMov"
        };
    }

    public static string SaveReportLabelKey(QcEntryKind kind) => kind switch
    {
        QcEntryKind.Dv => "SaveDvJson",
        _ => "SaveTsJson"
    };

    public static bool ShouldShowStatusFileName(bool recordingActive, bool qcActive, string? statusTitle) =>
        recordingActive || qcActive ||
        (!string.IsNullOrEmpty(statusTitle) &&
         (statusTitle.StartsWith("Qc", StringComparison.Ordinal) ||
          statusTitle.StartsWith("Ts", StringComparison.Ordinal) ||
          statusTitle.StartsWith("Dv", StringComparison.Ordinal)));
}
