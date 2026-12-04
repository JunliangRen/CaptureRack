using System.Globalization;
using CaptureRack.Uno;
using Xunit;

namespace CaptureRack.QualityControl.UT;

public sealed class UnoQcPresentationTests
{
    [Theory]
    [InlineData(QcStatus.Passed, "QC passed", QcSeverity.Success)]
    [InlineData(QcStatus.Cancelled, "QC cancelled", QcSeverity.Warning)]
    [InlineData(QcStatus.ToolsUnavailable, "FFmpeg tools unavailable", QcSeverity.Warning)]
    [InlineData(QcStatus.Failed, "QC failed", QcSeverity.Error)]
    public void MediaRetainsUnoTitlesDetailedSummaryAndEngineWarnings(QcStatus status, string title, QcSeverity severity)
    {
        var media = new OfflineQcResult.Media(new QcResult(status, "Specific engine summary", "sample.json",
            null, null, ["Original capture settings and signal events are unavailable for this file."]));
        var banner = UnoQcBanner.From(media);
        Assert.Equal(title, banner.Title);
        Assert.Equal(media.Report.Summary, banner.Detail);
        Assert.Equal(media.Report.Warnings, banner.Warnings);
        Assert.Equal(severity, banner.Severity);
        Assert.Equal(QcOutcome.From(media).Severity, banner.Severity);
    }

    [Fact]
    public void CleanSegmentReportsSuccessAfterDecoding() =>
        CheckFinishedSegment(0, null, QcSeverity.Success);

    [Fact]
    public void DecodedSegmentRetainsMissingFramesWarning() =>
        CheckFinishedSegment(2, null, QcSeverity.Warning);

    [Fact]
    public void DecodedSegmentRetainsQueueFailureWarning() =>
        CheckFinishedSegment(0, "Recording queue filled", QcSeverity.Warning);

    private static void CheckFinishedSegment(long missingFrames, string? error, QcSeverity severity)
    {
        var capture = new QcCaptureLog("Test source", "", "", "", "", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddSeconds(1), new(30, 48_048, "bt", 16, "v210", 720, 486),
            30, 0, missingFrames, 0, 30, null, null, [])
        { CaptureError = error };
        var media = new OfflineQcResult.Media(new QcResult(QcStatus.Passed, "Decoded 30 video frames.",
            "clip.capture.json", "clip.framemd5", "clip.mov.qctools.xml.gz", QcReports.CaptureWarnings(capture)));
        var banner = UnoQcBanner.From(media, capture);
        Assert.Equal("QC passed", banner.Title);
        Assert.Equal(media.Report.Summary, banner.Detail);
        Assert.Equal(severity, banner.Severity);
        Assert.Equal(media.Report.Warnings, banner.Warnings);
        if (error is not null)
            Assert.Contains(banner.Warnings, text => text.Contains(error, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false, "No audio samples were captured.")]
    [InlineData(false, true, "The file has no audio track.")]
    [InlineData(true, false, "No video frames were captured.")]
    [InlineData(true, true, "The file has no video track.")]
    public void PassedWithMissingSamplesUsesWinUiSeverityAndExplainsItOnce(bool video, bool missingTrack, string reason)
    {
        const string engineNote = "Original capture settings and signal events are unavailable for this file.";
        var media = new OfflineQcResult.Media(new QcResult(QcStatus.Passed, "Decoded", "sample.json", null, null,
            missingTrack ? [engineNote, reason] : [engineNote])
        {
            DecodedVideoFrames = video ? 0 : 3,
            DecodedAudioSampleFrames = video ? 5760 : 0
        });
        var banner = UnoQcBanner.From(media);
        Assert.Equal("QC passed", banner.Title);
        Assert.Equal(QcSeverity.Warning, banner.Severity);
        Assert.Equal(QcOutcome.From(media).Severity, banner.Severity);
        Assert.Equal([engineNote, reason], banner.Warnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingFieldFlagsKeepsExactlyOneWarningAlongsideEngineDiagnostics(bool engineIncludesWarning)
    {
        const string note = "3 decoded frames did not expose field flags.";
        var media = new OfflineQcResult.Media(new QcResult(QcStatus.Passed, "Decoded", "sample.json", null, null,
            engineIncludesWarning ? ["Original diagnostic", note] : ["Original diagnostic"])
        {
            DecodedVideoFrames = 3,
            DecodedAudioSampleFrames = 5760,
            VideoFramesWithoutFieldFlags = 3
        });
        var banner = UnoQcBanner.From(media);
        Assert.Equal("QC passed", banner.Title);
        Assert.Equal(QcSeverity.Warning, banner.Severity);
        Assert.Equal(["Original diagnostic", note], banner.Warnings);
    }

    [Theory]
    [InlineData("en-US", "de-DE", true)]
    [InlineData("de-DE", "fr-FR", true)]
    [InlineData("fr-FR", "en-US", true)]
    [InlineData("fr-FR", "en-US", false)]
    public void FieldFlagWarningMatchesTheSameCountAcrossCultures(string workerLocale, string uiLocale, bool includesWarning)
    {
        const long count = 1234;
        const string suffix = " decoded frames did not expose field flags.";
        var workerCulture = CultureInfo.GetCultureInfo(workerLocale);
        var engineWarning = count.ToString("N0", workerCulture) + suffix;
        string[] similar = ["1234 decoded frames had conflicting field flags.", "4,321" + suffix,
            "Alternate decoder: " + engineWarning, "1/234" + suffix];
        var warnings = includesWarning ? [.. similar, engineWarning] : similar;
        var report = new QcResult(QcStatus.Passed, "Decoded", "sample.json", null, null, warnings)
        {
            VideoFramesWithoutFieldFlags = count
        };
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(uiLocale);
            var banner = UnoQcBanner.From(new OfflineQcResult.Media(report));
            Assert.Equal(QcSeverity.Warning, banner.Severity);
            Assert.Equal([.. similar, includesWarning ? engineWarning : count.ToString("N0", CultureInfo.CurrentCulture) + suffix],
                banner.Warnings);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData(false, false, "TS structure passed", "No transport errors detected.", QcSeverity.Success)]
    [InlineData(true, false, "TS structure passed with warnings", "Review the transport warnings below.", QcSeverity.Warning)]
    [InlineData(true, true, "TS structure check failed", "Review the packet errors or trailing bytes below.", QcSeverity.Error)]
    public async Task TransportBannerAndExportMatchTheOriginalFileCheck(bool gap, bool truncated, string title,
        string detail, QcSeverity severity)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("capturerack-uno-ts-");
        try
        {
            const int packetSize = 188;
            var path = Path.Combine(folder.FullName, "clip.TS");
            var packets = TsFileTests.MakePackets(packetSize)[..(packetSize * 128)];
            if (gap)
            {
                for (var i = 70; i < 128; i++)
                    packets[i * packetSize + 3] = (byte)(0x10 | ((i + 1) % 16));
            }
            await File.WriteAllBytesAsync(path, truncated ? packets.AsMemory(0, packets.Length - 1) : packets, token);
            var original = TsFile.Analyze(path, cancellation: token);
            var current = Assert.IsType<OfflineQcResult.TransportStream>(await new OfflineFileQc(path).RunAsync(cancellation: token));
            var banner = UnoQcBanner.From(current);
            Assert.Equal((title, detail, severity), (banner.Title, banner.Detail, banner.Severity));
            Assert.Equal(QcOutcome.From(current).Severity, banner.Severity);
            Assert.Equal(gap ? 70L : null, current.Report.Analysis.FirstContinuityErrorPacket);
            Assert.Equal(truncated ? 187 : 0, current.Report.Analysis.TrailingBytes);
            Assert.Equal(original.ToJson(indented: true), current.Report.ToJson(indented: true));
            Assert.Empty(banner.Warnings);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(0, "DV structure passed", "No DV DIF framing errors detected.", QcSeverity.Success)]
    [InlineData(79, "DV structure check failed", "Review the frame errors or trailing bytes below.", QcSeverity.Error)]
    public async Task CancelledCheckCanBeFollowedImmediatelyByDvWithOriginalExport(int tail, string title,
        string detail, QcSeverity severity)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("capturerack-uno-dv-");
        try
        {
            var path = Path.Combine(folder.FullName, "clip.DV");
            var cancelled = await new OfflineFileQc(path).RunAsync(cancellation: new CancellationToken(true));
            var cancelBanner = UnoQcBanner.From(cancelled);
            Assert.Equal(("QC cancelled", "Open the file again to restart the check.", QcSeverity.Warning),
                (cancelBanner.Title, cancelBanner.Detail, cancelBanner.Severity));

            var frame = DvStreamTests.MakeFrame(0, 1);
            await File.WriteAllBytesAsync(path, [.. frame, .. frame.AsSpan(0, tail)], token);
            var original = DvFile.Analyze(path, token);
            var current = Assert.IsType<OfflineQcResult.Dv>(await new OfflineFileQc(path).RunAsync(cancellation: token));
            var banner = UnoQcBanner.From(current);
            Assert.Equal((title, detail, severity), (banner.Title, banner.Detail, banner.Severity));
            Assert.Equal(QcOutcome.From(current).Severity, banner.Severity);
            Assert.Equal(1, current.Report.Analysis.Frames);
            Assert.Equal(tail, current.Report.Analysis.TrailingBytes);
            Assert.Equal(original.ToJson(), current.Report.ToJson());
            Assert.Empty(banner.Warnings);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(QcStage.Inspecting, "Inspecting media streams")]
    [InlineData(QcStage.Decoding, "Decoding video and PCM and writing FrameMD5")]
    [InlineData(QcStage.Analyzing, "Analyzing video and audio for QCTools")]
    public void ProgressUsesTheOriginalMediaEngineMessage(QcStage stage, string text) =>
        Assert.Equal(text, QcReports.StageDescription(stage));
}
