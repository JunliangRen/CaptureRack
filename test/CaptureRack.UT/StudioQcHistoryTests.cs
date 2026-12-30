using System.Globalization;
using CaptureRack.App;
using CaptureRack.SignalCapture;
using CaptureRack.QualityControl;
using Xunit;

namespace CaptureRack.UT;

public sealed class StudioQcHistoryTests
{
    [Theory]
    [InlineData(QcStatus.Passed, TelemetrySeverity.Normal)]
    [InlineData(QcStatus.Cancelled, TelemetrySeverity.Caution)]
    [InlineData(QcStatus.ToolsUnavailable, TelemetrySeverity.Caution)]
    [InlineData(QcStatus.Failed, TelemetrySeverity.Danger)]
    public void LanguageChangeRetainsReportIdentityStageAndSeverity(QcStatus status, TelemetrySeverity severity)
    {
        var raw = new QcResult(status, "", "clip.capture.json", null, null, []);
        var entry = QcSessionHistoryEntry.FromResult("clip.mov", QcEntryKind.Mov, new OfflineQcResult.Media(raw),
            null, QcStage.Decoding, key => "en-" + key, CultureInfo.InvariantCulture);
        var translated = entry.Relocalize(key => "ja-" + key, CultureInfo.InvariantCulture);
        Assert.Equal(entry.Id, translated.Id);
        Assert.Equal(entry.CheckedAt, translated.CheckedAt);
        Assert.Equal(QcStage.Decoding, translated.LastStage);
        Assert.Equal(severity, translated.Severity);
        Assert.Same(raw, translated.MovResult);
        Assert.StartsWith("ja-", translated.Summary);
    }

    [Theory]
    [InlineData(QcStatus.Passed, TelemetrySeverity.Normal)]
    [InlineData(QcStatus.Failed, TelemetrySeverity.Danger)]
    public void FinishedCheckKeepsTheQueuedClipIdentityAndCaptureCounts(QcStatus status, TelemetrySeverity expected)
    {
        var capture = new QcCaptureLog("DeckLink", "", "", "", "", default, default,
            new(3, 4800, "", 16, "", 720, 486), 3, 0, 0, 0, 0, null, null, []);
        var pending = new QcSessionHistoryEntry(Guid.NewGuid(), "clip.mov", "clip.mov", QcEntryKind.Recording,
            DateTimeOffset.UnixEpoch, "QcChecking", "", TelemetrySeverity.Info, [], CaptureLog: capture);
        var report = new QcResult(status, "", "clip.capture.json", null, null, []);
        var row = pending.WithResult(QcEntryKind.Mov, new OfflineQcResult.Media(report), k => k, CultureInfo.InvariantCulture);
        Assert.Equal((pending.Id, pending.CheckedAt, pending.FilePath, pending.FileName), (row.Id, row.CheckedAt, row.FilePath, row.FileName));
        Assert.Null(pending.MediaCheckStatus);
        Assert.Equal(status, row.MediaCheckStatus);
        Assert.Equal(expected, row.Severity);
        Assert.Equal(QcEntryKind.Mov, row.Kind);
        Assert.Same(report, row.MovResult);
        Assert.Same(capture, row.CaptureLog);
        var failed = pending.WithQcFailure(new IOException("Cannot read file"));
        Assert.Equal(QcStatus.Failed, failed.MediaCheckStatus);
        Assert.Equal(pending with { TitleKey = "QcFailed", Summary = "Cannot read file", Severity = TelemetrySeverity.Danger }, failed);
    }

    [Theory]
    [InlineData(TelemetrySeverity.Normal, 0, "QcPassed", "SignalLock")]
    [InlineData(TelemetrySeverity.Info, 0, "QcChecking", "Info")]
    [InlineData(TelemetrySeverity.Caution, 1, "QcOneWarning", "Caution")]
    [InlineData(TelemetrySeverity.Danger, 2, "2 warnings", "Danger")]
    public void ResultSummaryShowsWarningCountAndKeepsSeverityIndependent(TelemetrySeverity severity,
        int count, string expected, string color)
    {
        var entry = QcSessionHistoryEntry.ForRecording(Guid.NewGuid(), "clip.mov",
            severity == TelemetrySeverity.Info ? "QcChecking" : "QcPassed", "", severity) with
        {
            Warnings = [.. Enumerable.Repeat("warning", count)]
        };
        Assert.Equal(expected, entry.ResultLabel(k => k == "QcWarningCount" ? "{0} warnings" : k, CultureInfo.InvariantCulture));
        Assert.Equal("Studio" + color + "SoftBrush", entry.ResultStyle.Soft);
        Assert.Equal("Studio" + color + "Brush", entry.ResultStyle.Solid);
    }

    [Theory]
    [InlineData("final.mov", QcEntryKind.Mov)]
    [InlineData("final.mp4", QcEntryKind.Mov)]
    [InlineData("final.mkv", QcEntryKind.Mov)]
    [InlineData("final.ts", QcEntryKind.TransportStream)]
    [InlineData("final.dv", QcEntryKind.Dv)]
    [InlineData("final.unknown", QcEntryKind.Recording)]
    public void QueueUsesThePublishedPathAndShowsNoFailureBeforeQcRuns(string name, QcEntryKind expected)
    {
        var active = QcSessionHistoryEntry.ForRecording(Guid.NewGuid(), "staging.mkv", "RecordingActive", "", TelemetrySeverity.Info);
        var path = Path.Combine("clips", name);
        var row = QcSessionHistoryEntry.ForPublishedRecording(path, null, active);
        Assert.Equal((active.Id, active.CheckedAt, path, name), (row.Id, row.CheckedAt, row.FilePath, row.FileName));
        Assert.Equal(expected, row.Kind);
        Assert.Equal("ClipQcQueued", row.TitleKey);
        Assert.Null(row.MediaCheckStatus);
    }

    [Fact]
    public void ViewingARecordedClipRetainsCaptureWarningsAfterLanguageChanges()
    {
        var capture = new QcCaptureLog("test", "", "", "", "", default, default, new(5, 8000, "", 16, "", 720, 486),
            5, 0, 2, 0, 1, 0, 0, []);
        var entry = QcSessionHistoryEntry.FromResult("clip.mov", QcEntryKind.Mov,
            new OfflineQcResult.Media(new(QcStatus.Passed, "", "clip.capture.json", null, null, [])), capture, null,
            key => key, CultureInfo.InvariantCulture);
        Assert.Equal(TelemetrySeverity.Caution, entry.Severity);
        Assert.Contains("QcWarnMissing", entry.Warnings);
        Assert.Contains("missing 2", entry.Relocalize(key => key == "QcWarnMissing" ? "missing {0}" : key,
            CultureInfo.InvariantCulture).Warnings);
    }

    [Theory]
    [InlineData(null, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(null, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    public void BackgroundCompletionPreservesSelectionAndForegroundWork(bool? sameSelection, bool busy, bool show)
    {
        var history = new QcSessionHistory();
        var first = QcSessionHistoryEntry.ForRecording(Guid.NewGuid(), "one.mov", "RecordingActive", "", TelemetrySeverity.Info);
        var second = first with { Id = Guid.NewGuid(), FilePath = "two.mov" };
        history.Record(first);
        history.Record(second);
        Guid? selection = sameSelection switch { true => first.Id, false => second.Id, null => null };
        var finished = first with { TitleKey = "QcPassed" };
        Assert.Equal(show, history.RecordBackground(finished, selection, busy));
        Assert.Equal(2, history.Entries.Count);
        Assert.Same(finished, history.Find(first.Id));
        Assert.Same(second, history.Find(second.Id));
    }

    [Theory]
    [InlineData(RfClipStage.Opening, "StartingRecording", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Recording, "RecordingActive", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Finalizing, "DsRecordFinalizing", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Queued, "RfQcQueued", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Verifying, "RfVerifyRamp", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Saved, "ClipSaved", TelemetrySeverity.Normal)]
    [InlineData(RfClipStage.Failed, "RecordingFailed", TelemetrySeverity.Danger)]
    public void RfHistoryRetainsClipIdentityStatusAndReport(RfClipStage stage, string key, TelemetrySeverity severity)
    {
        var report = stage is RfClipStage.Saved or RfClipStage.Failed
            ? new RfClipReport("clip.flac", 123, 123, "verified", "FIFO details") { SourceReportPath = "clip.flac.fifo.json" } : null;
        var clip = new RfClipEntry(Guid.NewGuid(), "clip.flac", stage, false, 123, report, "writer failed");
        var row = QcSessionHistoryEntry.ForRfClip(clip);
        Assert.Equal(clip.Id, row.Id);
        Assert.Equal(clip.StartedAt, row.CheckedAt);
        Assert.Equal(row.CheckedAt, QcSessionHistoryEntry.ForRfClip(clip with { Stage = RfClipStage.Finalizing }).CheckedAt);
        Assert.Equal(clip.Path, row.FilePath);
        Assert.Equal(clip.Status, row.Summary);
        Assert.Equal(report?.SourceReportPath, row.ReportFiles.ResolveArtifact("rf-source"));
        Assert.Equal(key, row.TitleKey);
        Assert.Equal(severity, row.Severity);
        Assert.Equal(report is null ? QcEntryKind.Recording : QcEntryKind.RfRecording, row.Kind);
        Assert.Same(report, row.Relocalize(k => k, CultureInfo.InvariantCulture).RfReport);
    }

    [Theory]
    [InlineData(RfClipStage.Queued, "RfQcQueued", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Verifying, "RfVerifyRamp", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Saved, "QcPassed", TelemetrySeverity.Normal)]
    [InlineData(RfClipStage.Failed, "QcFailed", TelemetrySeverity.Danger)]
    public void RampRowsKeepTheirResultAndFifoTargetAcrossLanguageChanges(RfClipStage stage, string title, TelemetrySeverity severity)
    {
        var presentation = new StudioRfHistory();
        string path = stage == RfClipStage.Failed ? "test.flac.partial" : "test.flac";
        var report = new RfClipReport(path, 600, 300, "result", "details");
        var clip = new RfClipEntry(Guid.NewGuid(), path, stage, false, 600, report, "sample 8 differs") { RampFileSamples = 300 };
        var row = presentation.Update(clip, _ => "{0} samples", CultureInfo.InvariantCulture);
        Assert.Equal(clip.Id, row.Id);
        Assert.Equal(clip.StartedAt, row.CheckedAt);
        Assert.Equal(title, row.TitleKey);
        Assert.Equal(severity, row.Severity);
        Assert.Equal(QcEntryKind.RfRamp, row.Kind);
        Assert.Equal(300, row.RfSampleCount);
        Assert.Equal("test.flac", row.FileName);
        Assert.Equal(stage == RfClipStage.Saved ? "test.flac" : "test.flac.partial", row.FilePath);
        Assert.Equal("test.flac.fifo.json", row.ReportFiles.ResolveArtifact("rf-fifo"));
        Assert.Equal(stage == RfClipStage.Failed ? clip.Error : "300 samples", row.Summary);
        var translated = row.Relocalize(_ => "N={0}", CultureInfo.InvariantCulture);
        Assert.Equal(stage == RfClipStage.Failed ? clip.Error : "N=300", translated.Summary);
        Assert.Same(report, translated.RfReport);
    }

    [Fact]
    public void RampCountTracksIdentitiesAcrossOverlappingClips()
    {
        var presentation = new StudioRfHistory();
        var first = new RfClipEntry(Guid.NewGuid(), "first.s16", RfClipStage.Queued, false) { RampFileSamples = 100 };
        var second = first with { Id = Guid.NewGuid(), Path = "second.s16" };
        void Apply(RfClipEntry clip, RfClipStage stage) =>
            presentation.Update(clip with { Stage = stage }, _ => "{0}", CultureInfo.InvariantCulture);
        Apply(first, RfClipStage.Queued);
        Apply(first, RfClipStage.Verifying);
        Assert.Equal(1, presentation.PendingCount);
        Apply(second, RfClipStage.Queued);
        Assert.Equal(2, presentation.PendingCount);
        Apply(first, RfClipStage.Failed);
        Apply(second, RfClipStage.Verifying);
        Assert.Equal(1, presentation.PendingCount);
        Apply(second, RfClipStage.Saved);
        Assert.Equal(0, presentation.PendingCount);
    }
}
