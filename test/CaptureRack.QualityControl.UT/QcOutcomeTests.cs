using System.Globalization;
using Xunit;

namespace CaptureRack.QualityControl.UT;

public sealed class QcOutcomeTests
{
    private static QcResult Media(QcStatus status = QcStatus.Passed, long? frames = 10, long? samples = 1000) =>
        new(status, "engine summary", "file.capture.json", "file.framemd5", "file.xml.gz", ["engine-only diagnostic"])
        {
            DecodedVideoFrames = frames,
            DecodedAudioSampleFrames = samples
        };

    [Theory]
    [InlineData(QcStatus.Passed, 10L, 1000L, "QcPassed", "QcDecoded", QcSeverity.Success)]
    [InlineData(QcStatus.Passed, 10L, 0L, "QcPassed", "QcDecoded", QcSeverity.Warning)]
    [InlineData(QcStatus.Passed, 0L, 1000L, "QcPassed", "QcDecoded", QcSeverity.Warning)]
    [InlineData(QcStatus.Passed, null, null, "QcPassed", "QcDecoded", QcSeverity.Success)]
    [InlineData(QcStatus.Failed, 10L, 0L, "QcFailed", "QcLogDetail", QcSeverity.Error)]
    [InlineData(QcStatus.Cancelled, null, null, "QcCancelled", "QcCancelledDetail", QcSeverity.Warning)]
    [InlineData(QcStatus.ToolsUnavailable, null, null, "QcUnavailable", "QcToolsDetail", QcSeverity.Warning)]
    public void MediaPresentationRetainsWinUiTitlesSeverityAndDecodedCounts(QcStatus status, long? video, long? audio,
        string title, string detail, QcSeverity severity)
    {
        var result = Media(status, video, audio);
        var outcome = QcOutcome.From(new OfflineQcResult.Media(result));
        Assert.Equal(title, outcome.TitleKey);
        Assert.Equal(severity, outcome.Severity);
        Assert.Equal(detail, outcome.Detail.Key);
        Assert.Equal(video == 0, outcome.Warnings.Any(w => w.Key == "QcWarnNoVideo"));
        Assert.Equal(audio == 0, outcome.Warnings.Any(w => w.Key == "QcWarnNoAudio"));
        Assert.DoesNotContain(outcome.Warnings, w => w.Key == result.Warnings[0]);
        if (status == QcStatus.Passed)
            Assert.Equal($"{video ?? 0}/{audio ?? 0}", outcome.Detail.Format(_ => "{0}/{1}", CultureInfo.InvariantCulture));
        else
            Assert.Empty(outcome.Detail.Arguments);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, "TsCheckPassed", QcSeverity.Success)]
    [InlineData(1, 0, 0, 0, "TsCheckWarnings", QcSeverity.Warning)]
    [InlineData(0, 1, 0, 0, "TsCheckWarnings", QcSeverity.Warning)]
    [InlineData(0, 0, 1, 0, "TsCheckWarnings", QcSeverity.Warning)]
    [InlineData(1, 1, 1, 1, "TsCheckFailed", QcSeverity.Error)]
    public void TransportErrorsAndStructuralFailureKeepTheirPrecedence(int tei, int continuity, int pcr, int trailing,
        string title, QcSeverity severity)
    {
        var stats = new TsStatistics { Packets = 128, Tei = tei, ContinuityErrors = continuity, PcrBackwards = pcr, TrailingBytes = trailing };
        var report = new TsFileReport("file", "ts188", stats);
        var outcome = QcOutcome.From(new OfflineQcResult.TransportStream(report));
        Assert.Equal(title, outcome.TitleKey);
        Assert.Equal(title + "Detail", outcome.Detail.Key);
        Assert.Equal(severity, outcome.Severity);
        Assert.Empty(outcome.Warnings);
    }

    [Theory]
    [InlineData(0, "DvCheckPassed", QcSeverity.Success)]
    [InlineData(1, "DvCheckFailed", QcSeverity.Error)]
    public void DvTitleUsesStructuralResult(long trailing, string title, QcSeverity severity)
    {
        var stats = new DvStatistics(120000 + trailing, 1, 0, trailing, 0, 0, null, null);
        var outcome = QcOutcome.From(new OfflineQcResult.Dv(new("file", stats)));
        Assert.Equal(title, outcome.TitleKey);
        Assert.Equal(title + "Detail", outcome.Detail.Key);
        Assert.Equal(severity, outcome.Severity);
        Assert.Empty(outcome.Warnings);
    }

    [Fact]
    public void CancelledStreamHasItsOwnWarningEvenWithoutAReport()
    {
        var outcome = QcOutcome.From(new OfflineQcResult.Cancelled());
        Assert.Equal(("QcCancelled", "QcCancelledDetail", QcSeverity.Warning), (outcome.TitleKey, outcome.Detail.Key, outcome.Severity));
        Assert.Empty(outcome.Warnings);
    }

    [Theory]
    [InlineData(OfflineFileKind.Media, "QcWriteFailed")]
    [InlineData(OfflineFileKind.TransportStream, "TsCheckFailed")]
    [InlineData(OfflineFileKind.Dv, "DvCheckFailed")]
    public void OpenAndWriteErrorsKeepFormatSpecificTitles(OfflineFileKind kind, string key) =>
        Assert.Equal(key, QcOutcome.FailureTitle(kind));

    [Fact]
    public void CaptureWarningsRetainOrderCountsAndLocalizationOnLanguageChange()
    {
        var timed = Capture() with
        {
            Expected = new(0, 0, "tt", 16, "raw", 720, 486),
            CaptureError = "disk full",
            InputModeChanged = true,
            VideoSignalLosses = [new(TimeSpan.Zero, TimeSpan.FromSeconds(1.5), false, true)],
            VideoSignalLossCount = 1,
            VideoSignalLossDuration = TimeSpan.FromSeconds(1.5),
            UnreadableNoInputFrames = 1,
            Timing = new(2, 3, 1, 5, 0, 96, 12, 84, null, new(10, 1000, 1048, 48, 48, 48, "reset")),
            ChannelClips = [0, 0, 1]
        };
        var report = Media() with { VideoFramesWithoutFieldFlags = 8 };
        var outcome = QcOutcome.From(new OfflineQcResult.Media(report), timed);
        Assert.Equal(QcSeverity.Warning, outcome.Severity);
        string[] expectedWarnings = ["QcWarnNoVideo", "QcWarnNoAudio", "QcWarnCaptureEnded", "QcWarnInputModeChange",
            "VideoLockSummary", "QcWarnNoInput", "QcWarnUnreadableNoInput", "QcWarnMissing", "QcWarnVideoTiming",
            "QcWarnAudioTiming", "QcWarnClipping", "QcWarnFieldFlags"];
        Assert.Equal(expectedWarnings, outcome.Warnings.Select(w => w.Key));
        var text = outcome.Warnings.Select(w => w.Format(key => key switch
        {
            "QcWarnCaptureEnded" => "ended {0}",
            "VideoLockSummary" => "losses {0}, duration {1:F1}",
            "QcWarnVideoTiming" or "QcWarnAudioTiming" => "{0}, {1}",
            _ => key
        }, CultureInfo.GetCultureInfo("fr-FR"))).ToArray();
        Assert.Equal("ended disk full", text[2]);
        Assert.Equal("losses 1, duration 1,5", text[4]);
        Assert.Equal("3, 1", text[8]);
        Assert.Equal("5, 84", text[9]);
        Assert.Equal("1.5", outcome.Warnings[4].Format(_ => "{1:F1}", CultureInfo.InvariantCulture));
        Assert.DoesNotContain(outcome.Warnings, warning => warning.Key == "QcWarnTimestamp");

        var incomplete = QcOutcome.MediaWarnings(timed, null);
        Assert.Equal(outcome.Warnings.Take(5).Select(w => w.Key), incomplete.Select(w => w.Key));
    }

    [Fact]
    public void CaptureExpectationsTakePrecedenceOverDecodedZerosAndMonoClipsAreIndependent()
    {
        var capture = Capture() with { NoInputFrames = 0, MissingVideoFrames = 0, RightClips = 1 };
        var report = Media(frames: 0, samples: 0);
        var warnings = QcOutcome.MediaWarnings(capture, report);
        string[] expectedWarnings = ["QcWarnTimestamp", "QcWarnClipping"];
        Assert.Equal(expectedWarnings, warnings.Select(w => w.Key));
        Assert.Equal("7", warnings[0].Format(_ => "{0}", CultureInfo.InvariantCulture));
        Assert.Single(QcOutcome.MediaWarnings(capture with { RightClips = 0, LeftClips = 1, TimestampRegressions = 0 }, report));
    }

    private static QcCaptureLog Capture() =>
        new("device", "driver", "video", "audio", "input", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            new(2, 3, "tt", 16, "raw", 720, 486), 2, 4, 2, 7, 1, 0, 0, []);

    [Fact]
    public void HistoryRetainsThirtyWithReplacementsInPlaceAcrossRelocalization()
    {
        var history = new QcHistory<Row>(e => e.Id);
        var rows = Enumerable.Range(1, 32).Select(i => new Row(Guid.NewGuid(), i.ToString(CultureInfo.InvariantCulture))).ToArray();
        foreach (var row in rows) history.Record(row);
        Assert.Equal(rows.Skip(2).Reverse(), history.Entries);
        Assert.Null(history.Find(rows[1].Id));
        var replaced = rows[8] with { Text = "finished" };
        history.Record(replaced);
        Assert.Equal(replaced, history.Entries[0]);
        var expected = history.Entries.Select(row => row with { Text = "translated " + row.Text }).ToArray();
        history.TransformAll(row => row with { Text = "translated " + row.Text });
        Assert.Equal(expected, history.Entries);
        Assert.Equal("translated finished", history.Find(replaced.Id)?.Text);
        history.Clear();
        Assert.Empty(history.Entries);
        Assert.Null(history.Find(replaced.Id));
    }

    private sealed record Row(Guid Id, string Text);

    [Fact]
    public void ReportActionsFollowMediaOutputsAndSidecarsAppearingOrDisappearing()
    {
        var folder = Directory.CreateTempSubdirectory("capturerack-report-");
        try
        {
            var media = Path.Combine(folder.FullName, "résultat.mkv");
            var result = Media();
            var files = new QcReportFiles(media, result);
            Assert.Equal((result.CaptureLog, result.FrameMd5, result.QcToolsReport), (files.CaptureLog, files.FrameMd5, files.QcToolsReport));
            Assert.Equal(media + ".recording.json", files.RecordingReport);
            Assert.False(files.HasRecordingReport);
            File.WriteAllText(files.RecordingReport, "{}");
            Assert.True(files.HasRecordingReport);
            File.Delete(files.RecordingReport);
            Assert.False(files.HasRecordingReport);
            Assert.Null(new QcReportFiles(media, result with { FrameMd5 = null }).FrameMd5);

            var queued = new QcReportFiles(media + ".PARTIAL", null);
            Assert.Null(queued.CaptureLog);
            Assert.Null(queued.FrameMd5);
            Assert.Null(queued.QcToolsReport);
            Assert.False(queued.HasRfFifoReport);
            Assert.Equal(media + ".fifo.json", queued.RfFifoReport);
            File.WriteAllText(queued.RfFifoReport, "{}");
            Assert.True(queued.HasRfFifoReport);
            Assert.True(files.HasRfFifoReport);
            Assert.Equal(media + ".partial.copy.fifo.json", new QcReportFiles(media + ".partial.copy", null).RfFifoReport);
        }
        finally { folder.Delete(true); }
    }
}
