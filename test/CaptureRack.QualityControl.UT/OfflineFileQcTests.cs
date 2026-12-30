using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Threading.Channels;
using Xunit;

namespace CaptureRack.QualityControl.UT;

public sealed class OfflineFileQcTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("capturerack-offline-qc-");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => folder.Delete(true);

    [Fact]
    public void MediaStatusFollowsItsReportWhenCopied()
    {
        var passed = new OfflineQcResult.Media(new QcResult(QcStatus.Passed, "done", "capture.json", null, null, []));
        var updated = passed with { Report = passed.Report with { Status = QcStatus.Failed } };
        Assert.Equal(QcStatus.Failed, updated.Status);
        Assert.Equal(QcStatus.Passed, passed.Status);
    }

    [Fact]
    public void FilePickerRetainsOriginalExtensionOrder() =>
        Assert.Equal([".mov", ".mp4", ".mkv", ".mpg", ".ts", ".ts192", ".m2t", ".dv"], OfflineFileQc.SupportedExtensions);

    [Theory]
    [InlineData(".MOV", OfflineFileKind.Media)]
    [InlineData(".mP4", OfflineFileKind.Media)]
    [InlineData(".MpG", OfflineFileKind.Media)]
    [InlineData(".MKV", OfflineFileKind.Media)]
    [InlineData(".ts", OfflineFileKind.TransportStream)]
    [InlineData(".TS192", OfflineFileKind.TransportStream)]
    [InlineData(".M2T", OfflineFileKind.TransportStream)]
    [InlineData(".dV", OfflineFileKind.Dv)]
    public void FileSelectionAndExecutionRecognizeTheSameExtensions(string extension, OfflineFileKind expected)
    {
        var path = Path.Combine(folder.FullName, "tape.01" + extension);
        Assert.Equal(expected, OfflineFileQc.Identify(path));
        Assert.Equal(expected, new OfflineFileQc(path).Kind);
        Assert.Equal(expected == OfflineFileKind.Media, QcReports.SupportsFile(path));
    }

    [Theory]
    [InlineData("input")]
    [InlineData("video.mkv.partial")]
    [InlineData("qc.ts.json")]
    public void UnsupportedFilesAreRejectedBeforeAnalysis(string path)
    {
        Assert.Null(OfflineFileQc.Identify(path));
        Assert.Throws<ArgumentException>(nameof(path), () => new OfflineFileQc(path));
    }

    [Theory]
    [InlineData(".Ts", 188, false, false)]
    [InlineData(".TS192", 192, true, false)]
    [InlineData(".M2t", 188, true, true)]
    [InlineData(".ts", 192, false, false)]
    public async Task TransportReportPreservesCountsFirstErrorAndExactExport(string extension, int stride, bool warning, bool truncated)
    {
        var path = Path.Combine(folder.FullName, "sample" + extension);
        var bytes = TsFileTests.MakePackets(stride);
        if (warning) bytes[70 * stride + stride - 188 + 1] |= 0x80; // Set TEI in packet 70.
        await File.WriteAllBytesAsync(path, truncated ? bytes.AsMemory(0, bytes.Length - 1) : bytes, Token);
        var baseline = TsFile.Analyze(path, cancellation: Token);
        var result = Assert.IsType<OfflineQcResult.TransportStream>(await new OfflineFileQc(path).RunAsync(cancellation: Token));
        Assert.Equal(truncated ? QcStatus.Failed : QcStatus.Passed, result.Status);
        Assert.Equal(8192 - (truncated ? 1 : 0), result.Report.Analysis.Packets);
        Assert.Equal(warning, result.Report.Analysis.HasTransportWarnings);
        Assert.Equal(warning ? 70L : null, result.Report.Analysis.FirstTeiPacket);
        Assert.Equal(truncated ? stride - 1 : 0, result.Report.Analysis.TrailingBytes);
        Assert.Equal(baseline.ToJson(indented: true), result.Report.ToJson(indented: true));
        var saved = Assert.IsType<OfflineQcResult.TransportStream>(await new OfflineFileQc(path).RunAfterRecordingAsync(cancellation: Token));
        Assert.Equal(result.Report.ToJson(indented: true), saved.Report.ToJson(indented: true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(79)]
    public async Task DvReportPreservesFramingAndExactExport(int trailingBytes)
    {
        var path = Path.Combine(folder.FullName, "sample.DV");
        var frame = DvStreamTests.MakeFrame(0, 1);
        await File.WriteAllBytesAsync(path, [.. frame, .. frame, .. frame.AsSpan(0, trailingBytes)], Token);
        var baseline = DvFile.Analyze(path, Token);
        var result = Assert.IsType<OfflineQcResult.Dv>(await new OfflineFileQc(path).RunAsync(cancellation: Token));
        Assert.Equal(trailingBytes == 0 ? QcStatus.Passed : QcStatus.Failed, result.Status);
        Assert.Equal(2, result.Report.Analysis.Frames);
        Assert.Equal(trailingBytes, result.Report.Analysis.TrailingBytes);
        Assert.Equal(baseline.ToJson(), result.Report.ToJson());
        var saved = Assert.IsType<OfflineQcResult.Dv>(await new OfflineFileQc(path).RunAfterRecordingAsync(cancellation: Token));
        Assert.Equal(result.Report.ToJson(), saved.Report.ToJson());
    }

    [Theory]
    [InlineData(".dv")]
    [InlineData(".ts")]
    public async Task CancelledStreamDoesNotOpenFileOrCreateArtifacts(string extension)
    {
        var path = Path.Combine(folder.FullName, "missing" + extension);
        var result = await new OfflineFileQc(path).RunAsync(cancellation: new CancellationToken(canceled: true));
        Assert.Equal(QcStatus.Cancelled, Assert.IsType<OfflineQcResult.Cancelled>(result).Status);
        Assert.Empty(folder.EnumerateFiles());
        await Assert.ThrowsAsync<FileNotFoundException>(() => new OfflineFileQc(path).RunAsync(cancellation: Token));
    }

    [Theory]
    [InlineData(null, "ffprobe")]
    [InlineData("ffmpeg", null)]
    public async Task MissingMediaToolsPreserveExistingEngineReport(string? ffmpeg, string? ffprobe)
    {
        var path = Path.Combine(folder.FullName, "sample.mp4");
        await File.WriteAllBytesAsync(path, new byte[8], Token);
        var result = Assert.IsType<OfflineQcResult.Media>(await new OfflineFileQc(path, (ffmpeg, ffprobe))
            .RunAsync(stageChanged: _ => Assert.Fail("A tool stage should not have started."), cancellation: Token));
        Assert.Equal(QcStatus.ToolsUnavailable, result.Status);
        Assert.Null(result.Report.FrameMd5);
        Assert.Null(result.Report.DecodedVideoFrames);
        Assert.NotEmpty(result.Report.Warnings);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(result.Report.CaptureLog, Token));
        Assert.Equal("ToolsUnavailable", json.RootElement.GetProperty("qc").GetProperty("status").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CameraReportFailureAlsoProtectsAnOlderEncodingReportWhenQcCannotDecode(bool cancelled)
    {
        var path = Path.Combine(folder.FullName, "saved.mp4");
        await File.WriteAllBytesAsync(path, new byte[16], Token);
        const string prior = """{"mode":"software_realtime","original":true}""";
        await File.WriteAllTextAsync(path + ".encoding.json", prior, Token);
        var check = new OfflineFileQc(path, ("missing-ffmpeg", Path.Combine(folder.FullName, "missing-ffprobe")))
        {
            RecordingReportError = "publication conflict"
        };
        var result = Assert.IsType<OfflineQcResult.Media>(await check.RunAfterRecordingAsync(
            cancellation: cancelled ? new CancellationToken(canceled: true) : Token));
        Assert.Equal(cancelled ? QcStatus.Cancelled : QcStatus.Failed, result.Status);
        Assert.Contains(result.Report.Warnings, s => s.Contains("publication conflict", StringComparison.Ordinal));
        Assert.Equal(prior, await File.ReadAllTextAsync(path + ".encoding.json", Token));
    }

    [Fact]
    public async Task PreCancelledMediaStillSavesCancelledSidecarAndNoPartialDecode()
    {
        var path = Path.Combine(folder.FullName, "cancelled.mov");
        await File.WriteAllBytesAsync(path, new byte[16], Token);
        var result = Assert.IsType<OfflineQcResult.Media>(await new OfflineFileQc(path, ("ffmpeg", "ffprobe"))
            .RunAsync(stageChanged: _ => Assert.Fail("Cancelled before inspecting."), cancellation: new CancellationToken(true)));
        Assert.Equal(QcStatus.Cancelled, result.Status);
        Assert.Null(result.Report.FrameMd5);
        Assert.Null(result.Report.QcToolsReport);
        Assert.Equal(new[] { path, result.Report.CaptureLog }.Order(), folder.EnumerateFiles().Select(file => file.FullName).Order());
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(result.Report.CaptureLog, Token));
        Assert.Equal(path, json.RootElement.GetProperty("file").GetString());
        var qc = json.RootElement.GetProperty("qc");
        Assert.Equal("Cancelled", qc.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, qc.GetProperty("decoded").ValueKind);
        Assert.Contains("Cancelled during inspecting media streams.", qc.GetProperty("problems").EnumerateArray().Select(problem => problem.GetString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueuedStageCannotReplaceNextFilesProgress(bool cancelled)
    {
        var first = Path.Combine(folder.FullName, "first.mov");
        await File.WriteAllBytesAsync(first, new byte[8], Token);
        var check = new OfflineFileQc(first, ("missing-ffmpeg", Path.Combine(folder.FullName, "missing-ffprobe")));
        var owner = new QueuedContext();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var stages = new List<QcStage>();
        var previousContext = SynchronizationContext.Current;
        Task<OfflineQcResult> checking;
        try
        {
            SynchronizationContext.SetSynchronizationContext(owner);
            checking = check.RunAsync(stageChanged: stages.Add, cancellation: stop.Token);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousContext); }

        var delayedStage = await owner.TakeAsync(Token);
        if (cancelled) stop.Cancel();
        var second = Path.Combine(folder.FullName, "second.dv");
        await File.WriteAllBytesAsync(second, DvStreamTests.MakeFrame(0, 1), Token);
        Assert.Equal(QcStatus.Passed, (await new OfflineFileQc(second).RunAsync(cancellation: Token)).Status);
        if (cancelled) delayedStage();
        if (!checking.IsCompleted)
            (await owner.TakeAsync(Token))(); // Deliver the first run's completion before the delayed stage.
        var result = await checking.WaitAsync(Timeout, Token);
        Assert.True(result.Status is QcStatus.Failed or QcStatus.Cancelled);
        if (!cancelled) delayedStage();
        Assert.Empty(stages);
    }

    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly Channel<Action> callbacks = Channel.CreateUnbounded<Action>();
        public override void Post(SendOrPostCallback callback, object? state) =>
            callbacks.Writer.TryWrite(() => callback(state));
        internal Task<Action> TakeAsync(CancellationToken token) =>
            callbacks.Reader.ReadAsync(token).AsTask().WaitAsync(Timeout, token);
    }

    [Fact]
    public async Task ManualMediaCheckPreservesDecoderCountsStagesAndArtifacts()
    {
        var path = Path.Combine(folder.FullName, "video.mkv");
        var (ffmpeg, ffprobe) = QcReports.FindTools();
        if (Environment.GetEnvironmentVariable("CAPTURERACK_TEST_SIGNAL_QC") == "1")
        {
            Assert.NotNull(ffmpeg);
            Assert.NotNull(ffprobe);
        }
        if (ffmpeg is not null && ffprobe is not null)
        {
            var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "-v", "error", "-f", "lavfi", "-i", "color=size=64x48:rate=25",
                         "-frames:v", "3", "-c:v", "ffv1", path })
                start.ArgumentList.Add(arg);
            using var writer = Process.Start(start)!;
            await writer.WaitForExitAsync(Token);
            Assert.Equal(0, writer.ExitCode);
        }
        else
        {
            await File.WriteAllBytesAsync(path, new byte[8], Token);
        }

        var expectedStages = new List<QcStage>();
        var baseline = await QcReports.RunAsync(path, stageChanged: expectedStages.Add, cancellation: Token);
        using var before = JsonDocument.Parse(await File.ReadAllTextAsync(baseline.CaptureLog, Token));
        var expectedMd5 = baseline.FrameMd5 is null ? null : await File.ReadAllTextAsync(baseline.FrameMd5, Token);
        var expectedScopes = baseline.QcToolsReport is null ? null : await ReadScopesAsync(baseline.QcToolsReport);
        var stages = new List<QcStage>();
        var result = Assert.IsType<OfflineQcResult.Media>(await Task.Run(
            () => new OfflineFileQc(path).RunAsync(stageChanged: stages.Add, cancellation: Token), Token));
        Assert.NotEqual(baseline.CaptureLog, result.Report.CaptureLog);
        Assert.Equal(baseline.Status, result.Status);
        Assert.Equal(baseline.Warnings, result.Report.Warnings);
        Assert.Equal(baseline.DecodedVideoFrames, result.Report.DecodedVideoFrames);
        Assert.Equal(baseline.DecodedAudioSampleFrames, result.Report.DecodedAudioSampleFrames);
        Assert.Equal(expectedStages, stages);
        if (ffmpeg is null || ffprobe is null)
        {
            Assert.Equal(QcStatus.ToolsUnavailable, result.Status);
            return;
        }
        Assert.Equal(QcStatus.Passed, result.Status);
        Assert.Equal([QcStage.Inspecting, QcStage.Decoding, QcStage.Analyzing], stages);
        Assert.Equal(3, result.Report.DecodedVideoFrames);
        Assert.Equal(0, result.Report.DecodedAudioSampleFrames);
        Assert.NotEqual(baseline.FrameMd5, result.Report.FrameMd5);
        Assert.Equal(expectedMd5, await File.ReadAllTextAsync(result.Report.FrameMd5!, Token));
        Assert.NotEqual(baseline.QcToolsReport, result.Report.QcToolsReport);
        Assert.Equal(expectedScopes, await ReadScopesAsync(result.Report.QcToolsReport!));
        var capture = new QcCaptureLog("Fixture", "", "", "", "", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            new QcExpectedMedia(3, 0, "progressive", 0, "FFV1", 64, 48), 3, 0, 0, 0, 0, null, null, []);
        var recording = new OfflineFileQc(path);
        var withoutLog = Assert.IsType<OfflineQcResult.Media>(await recording.RunAfterRecordingAsync(cancellation: Token));
        Assert.Equal(result.Status, withoutLog.Status);
        Assert.Equal(expectedMd5, await File.ReadAllTextAsync(withoutLog.Report.FrameMd5!, Token));
        Assert.Equal(expectedScopes, await ReadScopesAsync(withoutLog.Report.QcToolsReport!));
        var background = Assert.IsType<OfflineQcResult.Media>(await recording.RunAfterRecordingAsync(capture, Token)).Report;
        Assert.Equal(result.Status, background.Status);
        Assert.Equal(result.Report.DecodedVideoFrames, background.DecodedVideoFrames);
        Assert.Equal(result.Report.DecodedAudioSampleFrames, background.DecodedAudioSampleFrames);
        Assert.Equal(expectedMd5, await File.ReadAllTextAsync(background.FrameMd5!, Token));
        Assert.Equal(expectedScopes, await ReadScopesAsync(background.QcToolsReport!));

        using var after = JsonDocument.Parse(await File.ReadAllTextAsync(result.Report.CaptureLog, Token));
        foreach (var field in new[] { "status", "media", "decoded", "qcTools", "warnings", "problems" })
            Assert.Equal(before.RootElement.GetProperty("qc").GetProperty(field).GetRawText(),
                after.RootElement.GetProperty("qc").GetProperty(field).GetRawText());
    }

    private static async Task<string> ReadScopesAsync(string path)
    {
        await using var file = File.OpenRead(path);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var report = new StreamReader(gzip);
        return await report.ReadToEndAsync(Token);
    }
}
