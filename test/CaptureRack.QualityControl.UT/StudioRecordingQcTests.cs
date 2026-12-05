using System.Globalization;
using System.Text.Json;
using CaptureRack.App;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.QualityControl.UT;

public sealed class StudioRecordingQcTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("capturerack-recorded-qc-");
    public void Dispose() => folder.Delete(true);

    [Theory]
    [InlineData(".dv", 0)]
    [InlineData(".dv", 79)]
    [InlineData(".ts", 188)]
    [InlineData(".ts192", 192)]
    [InlineData(".mkv", 0)]
    public async Task PublishedFileUsesTheSameAnalyzerAndHistoryRow(string extension, int variant)
    {
        var path = Path.Combine(folder.FullName, "clip" + extension);
        var token = TestContext.Current.CancellationToken;
        byte[] bytes = extension switch
        {
            ".dv" => [.. DvStreamTests.MakeFrame(0, 1), .. new byte[variant]],
            ".mkv" => new byte[8], // Interrupted container: the media analyzer must still return its report.
            _ => TsFileTests.MakePackets(variant)
        };
        await File.WriteAllBytesAsync(path, bytes, token);
        var capture = new QcCaptureLog("test", "", "", "", "", default, default,
            new(1, 1600, "", 16, "", 720, 486), 1, 0, 0, 0, 0, null, null, []);
        var active = QcSessionHistoryEntry.ForRecording(Guid.NewGuid(), "staging.mkv", "RecordingActive", "", TelemetrySeverity.Info);
        var queued = QcSessionHistoryEntry.ForPublishedRecording(path, capture, active);
        var analyzer = new OfflineFileQc(path);
        var baseline = await analyzer.RunAfterRecordingAsync(capture, token);
        var culture = CultureInfo.InvariantCulture;
        string Label(string key) => culture.Name + "/" + key;
        var callbacks = new Queue<Action>();
        var rows = new List<QcSessionHistoryEntry>();
        var presenter = new StudioRecordingQc(callbacks.Enqueue, rows.Add, Label, () => culture);

        await presenter.CheckAsync(queued);
        Assert.Empty(rows);
        culture = CultureInfo.GetCultureInfo("ja-JP");
        foreach (var callback in callbacks) callback();
        Assert.Equal(2, rows.Count);
        Assert.Equal(queued with { TitleKey = "QcChecking" }, rows[0]);
        var expected = queued.WithResult(QcSessionHistoryEntry.KindFor(analyzer.Kind), baseline, Label, culture);
        var actual = rows[1];
        Assert.Equal((active.Id, active.CheckedAt, path, queued.Kind), (actual.Id, actual.CheckedAt, actual.FilePath, actual.Kind));
        Assert.Same(capture, actual.CaptureLog);
        Assert.Equal((expected.TitleKey, expected.Summary, expected.Severity), (actual.TitleKey, actual.Summary, actual.Severity));
        Assert.Equal(expected.Warnings.ToArray(), actual.Warnings.ToArray());
        Assert.Equal(expected.DvReport?.ToJson(), actual.DvReport?.ToJson());
        Assert.Equal(expected.TsReport?.ToJson(), actual.TsReport?.ToJson());
        Assert.Equal(expected.MovResult?.Status, actual.MovResult?.Status);
        if (expected.MovResult is { } media)
        {
            // Each analyzer run claims a separate sidecar for the same recording.
            var saved = Assert.IsType<QcResult>(actual.MovResult);
            Assert.NotEqual(media.CaptureLog, saved.CaptureLog);
            using var original = JsonDocument.Parse(await File.ReadAllBytesAsync(media.CaptureLog, token));
            using var current = JsonDocument.Parse(await File.ReadAllBytesAsync(saved.CaptureLog, token));
            foreach (var property in new[] { "file", "capture", "verificationBasis" })
                Assert.Equal(original.RootElement.GetProperty(property).GetRawText(), current.RootElement.GetProperty(property).GetRawText());
            var oldQc = original.RootElement.GetProperty("qc");
            var newQc = current.RootElement.GetProperty("qc");
            foreach (var property in new[] { "status", "decoded", "warnings" })
                Assert.Equal(oldQc.GetProperty(property).GetRawText(), newQc.GetProperty(property).GetRawText());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FormattingFailureIsPublishedAgainstTheSameClip(bool defer)
    {
        var path = Path.Combine(folder.FullName, "one.dv");
        await File.WriteAllBytesAsync(path, DvStreamTests.MakeFrame(0, 1), TestContext.Current.CancellationToken);
        var clip = QcSessionHistoryEntry.ForPublishedRecording(path, null);
        var callbacks = new Queue<Action>();
        var rows = new List<QcSessionHistoryEntry>();
        var presenter = new StudioRecordingQc(defer ? callbacks.Enqueue : action => action(), rows.Add,
            _ => throw new FormatException("Invalid result label"), () => CultureInfo.InvariantCulture);
        await presenter.CheckAsync(clip);
        foreach (var callback in callbacks) callback();

        Assert.Equal(["QcChecking", "QcFailed"], rows.Select(row => row.TitleKey));
        Assert.Equal((clip.Id, clip.FilePath, "Invalid result label"), (rows[1].Id, rows[1].FilePath, rows[1].Summary));
    }

    [Fact]
    public async Task ClosedViewCanDiscardBothUpdatesWhileMediaQcStillWritesItsReport()
    {
        var path = Path.Combine(folder.FullName, "closed.mkv");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(path, new byte[8], token);
        var entry = QcSessionHistoryEntry.ForPublishedRecording(path, null);
        int notifications = 0;
        var presenter = new StudioRecordingQc(_ => notifications++, _ => Assert.Fail("The view is closed."),
            _ => throw new InvalidOperationException("The view has released its resources."),
            () => throw new InvalidOperationException("The view has released its resources."));
        var queue = new RecordedClipQcQueue();
        await queue.EnqueueOnWorker(path, () => presenter.CheckAsync(entry)).WaitAsync(token);

        Assert.Equal(2, notifications);
        Assert.Equal(0, queue.Count);
        var report = Assert.Single(folder.GetFiles("*.capture.json"));
        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(report.FullName, token));
        Assert.Equal(path, json.RootElement.GetProperty("file").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("capture").ValueKind);
    }

    [Theory]
    [InlineData("missing.mov")]
    [InlineData("missing.ts")]
    [InlineData("missing.dv")]
    [InlineData("unsupported.xyz")]
    public async Task FailedReadLeavesTheNextPublishedClipCheckable(string missing)
    {
        var valid = Path.Combine(folder.FullName, "next.dv");
        await File.WriteAllBytesAsync(valid, DvStreamTests.MakeFrame(0, 1), TestContext.Current.CancellationToken);
        var first = QcSessionHistoryEntry.ForPublishedRecording(Path.Combine(folder.FullName, missing), null);
        var next = QcSessionHistoryEntry.ForPublishedRecording(valid, null);
        var rows = new List<QcSessionHistoryEntry>();
        var check = new StudioRecordingQc(action => action(), rows.Add, key => key, () => CultureInfo.InvariantCulture);
        var queue = new RecordedClipQcQueue();
        var failure = queue.EnqueueOnWorker(first.FilePath, () => check.CheckAsync(first));
        var success = queue.EnqueueOnWorker(next.FilePath, () => check.CheckAsync(next));
        await Task.WhenAll(failure, success).WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["QcChecking", "QcFailed", "QcChecking", "DvCheckPassed"], rows.Select(row => row.TitleKey));
        Assert.Equal([first.Id, first.Id, next.Id, next.Id], rows.Select(row => row.Id));
        Assert.Equal(TelemetrySeverity.Danger, rows[1].Severity);
        Assert.False(string.IsNullOrWhiteSpace(rows[1].Summary));
        Assert.Equal(1, rows[3].DvReport!.Analysis.Frames);
        Assert.Equal(0, queue.Count);
    }
}
