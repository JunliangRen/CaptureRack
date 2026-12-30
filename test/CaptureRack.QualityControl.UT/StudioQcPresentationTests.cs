using System.Globalization;
using System.Resources;
using CaptureRack.App;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.QualityControl.UT;

public sealed class StudioQcPresentationTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly ResourceManager Labels = new("CaptureRack.Studio.Labels", typeof(StudioQcPresentationTests).Assembly);
    private static string Label(string key, CultureInfo culture) => Labels.GetString(key, culture) ?? throw new KeyNotFoundException(key);
    private static string Label(string key) => Label(key, English);

    [Theory]
    [InlineData("en", "samples", "I/Q pairs")]
    [InlineData("zh-Hans", "个样本", "对 I/Q 样本")]
    [InlineData("zh-Hant", "個樣本", "對 I/Q 樣本")]
    [InlineData("ja", "サンプル", "組の I/Q サンプル")]
    public void PlaybackClockShowsTheSelectedFileUnitInEachLanguage(string language, string adc, string iq)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        var file = new RfPlaybackFile("input.s16", 24_000_000_000L, 40_000_000, false);
        string Translate(string key) => Label(key, culture);
        Assert.Equal("23,999,999,999 / 24,000,000,000 " + adc, file.FormatSampleRange(file.Samples - 1, Translate, culture));
        var pairs = file with { Path = "input.cu8", IsIq = true, Rate = 1_024_000 };
        Assert.Equal("0 / 24,000,000,000 " + iq, pairs.FormatSampleRange(0, Translate, culture));
        Assert.Equal("24,000,000,000 / 24,000,000,000 " + iq, pairs.FormatSampleRange(pairs.Samples, Translate, culture));
    }

    [Theory]
    [InlineData(OfflineFileKind.Media)]
    [InlineData(OfflineFileKind.Dv)]
    [InlineData(OfflineFileKind.TransportStream)]
    public void FailureBeforeInspectionHasNoStageOrCaptureWarnings(OfflineFileKind kind)
    {
        var entry = QcSessionHistoryEntry.FromFailure("missing", kind, new IOException("Missing input"), null, null, Label, English);
        Assert.Null(entry.LastStage);
        Assert.Null(entry.CaptureLog);
        Assert.Empty(entry.Warnings);
        Assert.Equal(Label(entry.TitleKey), entry.ResultLabel(Label, English));
    }

    [Theory]
    [InlineData(OfflineFileKind.Media, null, "QcStarting")]
    [InlineData(OfflineFileKind.Media, QcStage.Inspecting, "QcInspecting")]
    [InlineData(OfflineFileKind.Media, QcStage.Decoding, "QcDecoding")]
    [InlineData(OfflineFileKind.Media, QcStage.Analyzing, "QcAnalyzing")]
    [InlineData(OfflineFileKind.Dv, null, "DvChecking")]
    [InlineData(OfflineFileKind.TransportStream, null, "TsChecking")]
    public void ForegroundStageKeepsPriorityAcrossLanguages(OfflineFileKind kind, QcStage? stage, string expected)
    {
        var activity = new StudioQcActivity(StudioQcActivity.FileStage(kind, stage), 2, 1);
        foreach (var name in new[] { "en", "zh-Hans", "zh-Hant", "ja" })
        {
            var culture = CultureInfo.GetCultureInfo(name);
            Assert.True(activity.IsActive);
            Assert.Equal(Label(expected, culture), activity.Caption(key => Label(key, culture), culture));
        }
    }

    [Theory]
    [InlineData(0, 0, null)]
    [InlineData(0, 2, "RfQcQueueRunning")]
    [InlineData(3, 0, "ClipQcQueueRunning")]
    [InlineData(2, 3, "ClipQcQueueRunning")]
    public void FinishingForegroundRevealsRemainingChecks(int media, int ramps, string? expected)
    {
        var recovering = new StudioQcActivity("MkvRecovering", media, ramps);
        Assert.Equal(Label("MkvRecovering"), recovering.Caption(Label, English));
        var background = recovering with { ForegroundKey = null };
        Assert.Equal(expected != null, background.IsActive);
        Assert.Equal(expected is null ? "" : string.Format(English, Label(expected), media + ramps),
            background.Caption(Label, English));
    }

    [Fact]
    public void CancelTargetsOnlyTheCurrentForegroundCheck()
    {
        using var stop = new CancellationTokenSource();
        static StudioQcActivity Read(CancellationTokenSource? foreground) => StudioQcActivity.From("QcDecoding", foreground, 0, 1);
        Assert.True(Read(stop).CanCancel);
        stop.Cancel();
        Assert.True(Read(stop).IsActive);
        Assert.False(Read(stop).CanCancel);
        Assert.Equal(Label("QcDecoding"), Read(stop).Caption(Label, English));
        Assert.False(Read(null).CanCancel);
        Assert.Equal(string.Format(English, Label("RfQcQueueRunning"), 1), Read(null).Caption(Label, English));
    }

    [Fact]
    public void LatestFollowsBackgroundUpdatesWhileAnotherReportRemainsSelected()
    {
        var reports = new QcSessionHistory(2);
        var a = QcSessionHistoryEntry.ForPublishedRecording("a.dv", null);
        var b = QcSessionHistoryEntry.ForPublishedRecording("b.ts", null);
        reports.Record(a);
        reports.Record(b);
        Assert.Same(b, reports.Latest);
        var failed = a.WithQcFailure(new IOException("read"));
        Assert.False(reports.RecordBackground(failed, b.Id, true));
        Assert.Same(failed, reports.Latest);
        Assert.Same(b, reports.Find(b.Id));
        reports.TransformAll(row => row with { Summary = "localized" });
        Assert.Equal("localized", reports.Latest!.Summary);
        reports.Clear();
        Assert.Null(reports.Latest);
    }

    private static QcSessionHistoryEntry Present(OfflineQcResult result, string path = "clip.mov", QcCaptureLog? capture = null) =>
        QcSessionHistoryEntry.FromResult(path, QcSessionHistoryEntry.KindFor(OfflineFileQc.Identify(path)!.Value),
            result, capture, null, Label, English);

    [Theory]
    [InlineData(QcStatus.Passed, "QcPassed", "QcDecoded", TelemetrySeverity.Normal)]
    [InlineData(QcStatus.Cancelled, "QcCancelled", "QcCancelledDetail", TelemetrySeverity.Caution)]
    [InlineData(QcStatus.ToolsUnavailable, "QcUnavailable", "QcToolsDetail", TelemetrySeverity.Caution)]
    [InlineData(QcStatus.Failed, "QcFailed", "QcLogDetail", TelemetrySeverity.Danger)]
    public void MediaEntryKeepsTheDetailedEngineReport(QcStatus status, string title, string detail, TelemetrySeverity severity)
    {
        var report = new QcResult(status, "Specific engine summary", "sample.json", null, null, ["Engine diagnostic"])
        { DecodedVideoFrames = 30, DecodedAudioSampleFrames = 48_048 };
        var entry = Present(new OfflineQcResult.Media(report));
        Assert.Same(report, entry.MovResult);
        Assert.Equal((title, severity), (entry.TitleKey, entry.Severity));
        Assert.Equal(string.Format(English, Label(detail), 30, 48_048), entry.Summary);
        Assert.Empty(entry.Warnings);
        Assert.Equal(Label(title), entry.ResultLabel(Label, English));
    }

    private static QcCaptureLog Capture(long missing = 0, string? error = null) =>
        new("Test source", "", "", "", "", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(1),
            new(30, 48_048, "bt", 16, "v210", 720, 486), 30, 0, missing, 0, 30, null, null, [])
        { CaptureError = error };

    [Theory]
    [InlineData(0, null, 0)]
    [InlineData(2, null, 1)]
    [InlineData(0, "Recording queue filled", 1)]
    [InlineData(2, "Recording queue filled", 2)]
    public void FinishedSegmentWarnsForEachCaptureProblem(long missing, string? error, int count)
    {
        var capture = Capture(missing, error);
        var entry = Present(new OfflineQcResult.Media(new(QcStatus.Passed, "Decoded", "", null, null, [])), capture: capture);
        List<string> expected = [];
        if (error != null) expected.Add(string.Format(English, Label("QcWarnCaptureEnded"), error));
        if (missing > 0) expected.Add(string.Format(English, Label("QcWarnMissing"), missing));
        Assert.Equal(expected, entry.Warnings);
        Assert.Equal(count == 0 ? TelemetrySeverity.Normal : TelemetrySeverity.Caution, entry.Severity);
        var label = count switch { 0 => Label("QcPassed"), 1 => Label("QcOneWarning"), _ => string.Format(English, Label("QcWarningCount"), count) };
        Assert.Equal(label, entry.ResultLabel(Label, English));
    }

    [Theory]
    [InlineData(0, 5760, "QcWarnNoVideo")]
    [InlineData(3, 0, "QcWarnNoAudio")]
    public void MissingSamplesExplainWarningOnce(long frames, long samples, string key)
    {
        var report = new QcResult(QcStatus.Passed, "Decoded", "", null, null, [Label(key), "Original diagnostic"])
        { DecodedVideoFrames = frames, DecodedAudioSampleFrames = samples };
        var entry = Present(new OfflineQcResult.Media(report));
        Assert.Equal(TelemetrySeverity.Caution, entry.Severity);
        Assert.Equal([Label(key)], entry.Warnings);
        Assert.Same(report, entry.MovResult);
    }

    [Theory]
    [InlineData("en-US", "zh-Hans")]
    [InlineData("fr-FR", "zh-Hant")]
    [InlineData("de-DE", "ja")]
    public void LanguageChangeReformatsFieldCountAndPreservesExport(string workerLocale, string uiLocale)
    {
        const int count = 1234;
        var engine = count.ToString("N0", CultureInfo.GetCultureInfo(workerLocale)) + " decoded frames did not expose field flags.";
        var report = new QcResult(QcStatus.Passed, "Decoded", "", null, null, [engine, "Original diagnostic"])
        { DecodedVideoFrames = count, DecodedAudioSampleFrames = 48_048, VideoFramesWithoutFieldFlags = count };
        var entry = Present(new OfflineQcResult.Media(report));
        var ui = CultureInfo.GetCultureInfo(uiLocale);
        var translated = entry.Relocalize(key => Label(key, ui), ui);
        Assert.Equal(["1,234 decoded frames did not expose field flags."], entry.Warnings);
        Assert.Equal([string.Format(ui, Label("QcWarnFieldFlags", ui), count)], translated.Warnings);
        Assert.NotEqual(entry.Warnings[0], translated.Warnings[0]);
        Assert.Equal(string.Format(ui, Label("QcDecoded", ui), count, 48_048), translated.Summary);
        Assert.Equal(entry.Id, translated.Id);
        Assert.Equal(entry.CheckedAt, translated.CheckedAt);
        Assert.Same(report, translated.MovResult);
        Assert.Equal([engine, "Original diagnostic"], report.Warnings);
    }

    [Theory]
    [InlineData("check.mov", "QcWriteFailed", QcEntryKind.Mov)]
    [InlineData("check.ts", "TsCheckFailed", QcEntryKind.TransportStream)]
    [InlineData("check.dv", "DvCheckFailed", QcEntryKind.Dv)]
    public void FailedCheckPreservesStageAndOriginalFailure(string file, string title, QcEntryKind kind)
    {
        var path = Path.Combine("input", file);
        var capture = Capture(error: "Disk full");
        var entry = QcSessionHistoryEntry.FromFailure(path, OfflineFileQc.Identify(path)!.Value, new IOException("Read failed"),
            capture, QcStage.Inspecting, Label, English);
        Assert.Equal((path, file, kind, title, "Read failed", TelemetrySeverity.Danger),
            (entry.FilePath, entry.FileName, entry.Kind, entry.TitleKey, entry.Summary, entry.Severity));
        Assert.Equal(QcStage.Inspecting, entry.LastStage);
        Assert.Same(capture, entry.CaptureLog);
        Assert.NotEqual(Guid.Empty, entry.Id);
        var japanese = CultureInfo.GetCultureInfo("ja");
        var translated = entry.Relocalize(key => Label(key, japanese), japanese);
        Assert.Equal(entry.Summary, translated.Summary);
        if (kind == QcEntryKind.Mov)
        {
            Assert.Equal([string.Format(English, Label("QcWarnCaptureEnded"), "Disk full")], entry.Warnings);
            Assert.Equal([string.Format(japanese, Label("QcWarnCaptureEnded", japanese), "Disk full")], translated.Warnings);
        }
        else
        {
            Assert.Empty(entry.Warnings);
            Assert.Empty(translated.Warnings);
        }
    }

    [Theory]
    [InlineData(false, false, "TsCheckPassed", TelemetrySeverity.Normal)]
    [InlineData(true, false, "TsCheckWarnings", TelemetrySeverity.Caution)]
    [InlineData(true, true, "TsCheckFailed", TelemetrySeverity.Danger)]
    public async Task TransportEntryAndExportMatchTheOriginalFileCheck(bool gap, bool truncated, string title,
        TelemetrySeverity severity)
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
            var entry = Present(current, path);
            Assert.Equal((title, Label(title + "Detail"), severity), (entry.TitleKey, entry.Summary, entry.Severity));
            Assert.Same(current.Report, entry.TsReport);
            Assert.Equal(gap ? 70L : null, current.Report.Analysis.FirstContinuityErrorPacket);
            Assert.Equal(truncated ? 187 : 0, current.Report.Analysis.TrailingBytes);
            Assert.Equal(original.ToJson(indented: true), current.Report.ToJson(indented: true));
            Assert.Empty(entry.Warnings);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(0, "DvCheckPassed", TelemetrySeverity.Normal)]
    [InlineData(79, "DvCheckFailed", TelemetrySeverity.Danger)]
    public async Task CancelledCheckCanBeFollowedImmediatelyByDvWithOriginalExport(int tail, string title,
        TelemetrySeverity severity)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("capturerack-uno-dv-");
        try
        {
            var path = Path.Combine(folder.FullName, "clip.DV");
            var cancelled = await new OfflineFileQc(path).RunAsync(cancellation: new CancellationToken(true));
            var cancellation = Present(cancelled, path);
            Assert.Equal(("QcCancelled", Label("QcCancelledDetail"), TelemetrySeverity.Caution),
                (cancellation.TitleKey, cancellation.Summary, cancellation.Severity));

            var frame = DvStreamTests.MakeFrame(0, 1);
            await File.WriteAllBytesAsync(path, [.. frame, .. frame.AsSpan(0, tail)], token);
            var original = DvFile.Analyze(path, token);
            var current = Assert.IsType<OfflineQcResult.Dv>(await new OfflineFileQc(path).RunAsync(cancellation: token));
            var entry = Present(current, path);
            Assert.Equal((title, Label(title + "Detail"), severity), (entry.TitleKey, entry.Summary, entry.Severity));
            Assert.Same(current.Report, entry.DvReport);
            Assert.Equal(1, current.Report.Analysis.Frames);
            Assert.Equal(tail, current.Report.Analysis.TrailingBytes);
            Assert.Equal(original.ToJson(), current.Report.ToJson());
            Assert.Empty(entry.Warnings);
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
