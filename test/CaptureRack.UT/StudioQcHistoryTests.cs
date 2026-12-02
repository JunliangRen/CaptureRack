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
    [InlineData(RfClipStage.Opening, "RecordingActive", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Recording, "RecordingActive", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Finalizing, "DsRecordFinalizing", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Verifying, "RfVerifyRamp", TelemetrySeverity.Info)]
    [InlineData(RfClipStage.Saved, "ClipSaved", TelemetrySeverity.Normal)]
    [InlineData(RfClipStage.Failed, "RecordingFailed", TelemetrySeverity.Danger)]
    public void RfHistoryRetainsClipIdentityStatusAndReport(RfClipStage stage, string key, TelemetrySeverity severity)
    {
        var report = stage is RfClipStage.Saved or RfClipStage.Failed
            ? new RfClipReport("clip.flac", 123, 123, "verified", "FIFO details") : null;
        var clip = new RfClipEntry(Guid.NewGuid(), "clip.flac", stage, false, 123, report, "writer failed");
        var row = QcSessionHistoryEntry.ForRfClip(clip);
        Assert.Equal(clip.Id, row.Id);
        Assert.Equal(clip.Path, row.FilePath);
        Assert.Equal(clip.Status, row.Summary);
        Assert.Equal(key, row.TitleKey);
        Assert.Equal(severity, row.Severity);
        Assert.Equal(report is null ? QcEntryKind.Recording : QcEntryKind.RfRecording, row.Kind);
        Assert.Same(report, row.Relocalize(k => k, CultureInfo.InvariantCulture).RfReport);
    }
}
