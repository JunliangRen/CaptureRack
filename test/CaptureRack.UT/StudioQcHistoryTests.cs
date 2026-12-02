using System.Globalization;
using CaptureRack.App;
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
}
