using System.Globalization;
using System.Text.Json;
using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using CaptureRack.Recording;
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
        CultureInfo CurrentCulture() => culture;
        var presenter = new StudioRecordingQc(callbacks.Enqueue, rows.Add, Label, CurrentCulture, new RecordedClipQcQueue().Enqueue);

        await presenter.PublishedAsync(path, capture, active);
        Assert.Empty(rows);
        culture = CultureInfo.GetCultureInfo("ja-JP");
        foreach (var callback in callbacks) callback();
        Assert.Equal(3, rows.Count);
        Assert.Equal(queued, rows[0]);
        Assert.Equal(queued with { TitleKey = "QcChecking" }, rows[1]);
        var expected = queued.WithResult(QcSessionHistoryEntry.KindFor(analyzer.Kind), baseline, Label, culture);
        var actual = rows[2];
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
        var clip = QcSessionHistoryEntry.ForRecording(Guid.NewGuid(), path, "RecordingActive", "", TelemetrySeverity.Info);
        var callbacks = new Queue<Action>();
        var rows = new List<QcSessionHistoryEntry>();
        var presenter = new StudioRecordingQc(defer ? callbacks.Enqueue : action => action(), rows.Add,
            _ => throw new FormatException("Invalid result label"), () => CultureInfo.InvariantCulture, new RecordedClipQcQueue().Enqueue);
        await presenter.PublishedAsync(path, null, clip);
        foreach (var callback in callbacks) callback();

        Assert.Equal(["ClipQcQueued", "QcChecking", "QcFailed"], rows.Select(row => row.TitleKey));
        Assert.Equal((clip.Id, clip.FilePath, "Invalid result label"), (rows[2].Id, rows[2].FilePath, rows[2].Summary));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedViewCanDiscardUpdatesWhileMediaQcStillWritesItsReport(bool disposed)
    {
        var path = Path.Combine(folder.FullName, "closed.mkv");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(path, new byte[8], token);
        var queue = new RecordedClipQcQueue();
        int notifications = 0;
        var presenter = new StudioRecordingQc(_ =>
        {
            notifications++;
            ObjectDisposedException.ThrowIf(disposed, this);
        }, _ => Assert.Fail("The view is closed."),
            _ => throw new InvalidOperationException("The view has released its resources."),
            () => throw new InvalidOperationException("The view has released its resources."), queue.EnqueueOnWorker);
        await presenter.PublishedAsync(path, null).WaitAsync(token);

        Assert.Equal(3, notifications);
        Assert.Equal(0, queue.Count);
        var report = Assert.Single(folder.GetFiles("*.capture.json"));
        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(report.FullName, token));
        Assert.Equal(path, json.RootElement.GetProperty("file").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("capture").ValueKind);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TwoPublishedClipsReserveReportsAndFinishInOrderAcrossClose(bool worker, bool showWhileRecording)
    {
        var token = TestContext.Current.CancellationToken;
        var queue = new RecordedClipQcQueue();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbacks = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var history = new QcSessionHistory();
        var updates = new List<QcSessionHistoryEntry>();
        var presenter = new StudioRecordingQc(callbacks.Enqueue, row =>
        {
            updates.Add(row);
            history.Record(row);
        }, key => key, () => CultureInfo.InvariantCulture, worker ? queue.EnqueueOnWorker : queue.Enqueue);
        var one = Path.Combine(folder.FullName, "a.dv");
        var two = Path.Combine(folder.FullName, "b.dv");
        await File.WriteAllBytesAsync(one, DvStreamTests.MakeFrame(0, 1), token);
        await File.WriteAllBytesAsync(two, DvStreamTests.MakeFrame(4, 2), token);

        _ = queue.EnqueueOnWorker("held.mov", () => release.Task);
        var openedOne = showWhileRecording ? presenter.Started(one) : null;
        var first = presenter.PublishedAsync(one, null, openedOne);
        var openedTwo = showWhileRecording ? presenter.Started(two) : null;
        var second = presenter.PublishedAsync(two, null, openedTwo);
        var closing = queue.Completion;
        try
        {
            Assert.Equal(3, queue.Count);
            Assert.True(await queue.UsesReportPathsAsync(one));
            Assert.True(await queue.UsesReportPathsAsync(two));
            Assert.False(closing.IsCompleted);
            Assert.Equal(showWhileRecording ? 4 : 2, callbacks.Count);
            Assert.Empty(updates);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(first, second, closing).WaitAsync(token);

        Assert.Equal(0, queue.Count);
        Assert.False(await queue.UsesReportPathsAsync(one));
        Assert.False(await queue.UsesReportPathsAsync(two));
        while (callbacks.TryDequeue(out var apply)) apply();
        if (showWhileRecording)
        {
            Assert.Equal(openedOne, updates[0]);
            Assert.Equal(openedTwo, updates[2]);
            Assert.NotEqual(openedOne!.Id, openedTwo!.Id);
        }
        var published = updates.Where(row => row.TitleKey != "RecordingActive").ToArray();
        Assert.Equal(["ClipQcQueued", "ClipQcQueued", "QcChecking", "DvCheckPassed", "QcChecking", "DvCheckPassed"],
            published.Select(row => row.TitleKey));
        Assert.Equal([one, two, one, one, two, two], published.Select(row => row.FilePath));
        Assert.Equal(2, history.Entries.Count);
        foreach (var row in history.Entries)
        {
            Assert.True(row.DvReport!.Success);
            Assert.All(updates.Where(item => item.FilePath == row.FilePath),
                item => Assert.Equal((row.Id, row.CheckedAt), (item.Id, item.CheckedAt)));
        }
    }

    [Fact]
    public async Task ReservationPrecedesQueuedNotificationEvenIfTheWorkerCanStartImmediately()
    {
        var path = Path.Combine(folder.FullName, "immediate.dv");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(path, DvStreamTests.MakeFrame(0, 1), token);
        var rows = new List<string>();
        bool reserved = false;
        bool finished = false;
        async Task Schedule(string file, Func<Task> run)
        {
            Assert.Equal(path, file);
            reserved = true;
            await run();
            finished = true;
        }
        var presenter = new StudioRecordingQc(action => action(), row =>
        {
            Assert.True(reserved);
            Assert.False(finished);
            rows.Add(row.TitleKey);
        }, key => key, () => CultureInfo.InvariantCulture, Schedule);
        await presenter.PublishedAsync(path, null).WaitAsync(token);
        Assert.True(finished);
        Assert.Equal(["ClipQcQueued", "QcChecking", "DvCheckPassed"], rows);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("saved.mov")]
    [InlineData("after-remux.mp4")]
    [InlineData("signal.mkv.partial.mkv")]
    [InlineData(".capturerack-movie.partial")]
    public void RecordingFailureRetainsClipIdentityAndTheLastKnownPath(string? published)
    {
        var history = new QcSessionHistory();
        var presenter = new StudioRecordingQc(action => action(), row => history.Record(row),
            key => key, () => CultureInfo.InvariantCulture, (_, _) => throw new InvalidOperationException("Unexpected QC"));
        var active = presenter.Started(Path.Combine(folder.FullName, "target.mkv"));
        Assert.Equal("RecordingActive", Assert.Single(history.Entries).TitleKey);
        var saved = published == null ? null : Path.Combine(folder.FullName, published);
        presenter.Failed(active, new IOException("checkpoint conflict"), saved);
        var failed = Assert.Single(history.Entries);
        Assert.Equal((active.Id, active.CheckedAt), (failed.Id, failed.CheckedAt));
        Assert.Equal((saved ?? active.FilePath, published ?? "target.mkv"), (failed.FilePath, failed.FileName));
        Assert.Equal(("RecordingFailed", "checkpoint conflict", TelemetrySeverity.Danger),
            (failed.TitleKey, failed.Summary, failed.Severity));
        Assert.Equal(saved ?? active.FilePath, failed.ReportFiles.ResolveArtifact("video"));
        Assert.Equal(folder.FullName, failed.ReportFiles.ResolveArtifact("folder"));
        Assert.Null(failed.MovResult);
        Assert.Null(failed.ReportFiles.CaptureLog);
    }

    [Theory]
    [InlineData("V4L2", RecordingOutput.Native, false)]
    [InlineData("AVFoundation", RecordingOutput.Native, true)]
    [InlineData("V4L2", RecordingOutput.Ffv1, true)]
    [InlineData("AVFoundation", RecordingOutput.Ffv1, false)]
    public async Task CameraReportCollisionChecksRealMediaWithoutUsingOrUpdatingEitherOldReport(
        string backend, RecordingOutput output, bool forceMkv)
    {
        var tools = QcReports.FindTools();
        Assert.SkipWhen(tools is not (not null, not null), "Requires FFmpeg and FFprobe.");
        var token = TestContext.Current.CancellationToken;
        var target = Path.Combine(folder.FullName, "clip.mkv");
        var profile = new RecordingEncoding(output, AudioCodec: RecordingAudioCodec.Pcm);
        if (forceMkv)
            foreach (var ext in new[] { ".mov", ".mp4" })
                await File.WriteAllTextAsync(Path.ChangeExtension(target, ext), "prior clip", token);
        const string prior = """{"mode":"software_realtime","note":"do not update"}""";
        string? chosen = null;
        var writer = CameraPacketRecording.StartPackedVideo(target, backend, "fixture", "UYVY", 160, 120, 400000, 0,
            profile, tools, new("PCM", 16, 48000, 2, null), null, attempt =>
            {
                if (attempt.Status != NativeContainerStatus.Selected) return;
                chosen = Path.ChangeExtension(target, attempt.Container.ToLowerInvariant());
                File.WriteAllText(chosen + ".encoding.json", prior);
                File.WriteAllText(NativeCaptureReport.PathFor(chosen), "foreign report");
            });
        for (var i = 0; i < 12; i++)
        {
            var start = TimeSpan.FromMilliseconds(40 * i);
            var end = start + TimeSpan.FromMilliseconds(40);
            writer.Accept(true, new(new byte[160 * 120 * 2], false, start, end));
            writer.Accept(false, new(new byte[1920 * 4], false, start, end));
        }
        writer.Complete();
        var path = await writer.Completion.WaitAsync(token);
        Assert.Equal(chosen, path);
        if (forceMkv) Assert.Equal(target, path);
        var result = CameraClipResult.Resolve(profile, path, writer.PartialPath, writer.ReportError, null);
        Assert.Null(result.ReportPath);
        Assert.Null(result.PartialPath);
        Assert.NotNull(result.ReportError);
        Assert.Equal(path, result.PublishedPath);
        Assert.True(File.Exists(path));
        Assert.Equal(profile.IsSoftware, File.Exists(writer.PartialPath + ".checkpoint.json"));

        var rows = new List<QcSessionHistoryEntry>();
        static string Label(string key) => key == "DsReportWriteFailed" ? "Report failure {0} {1}" : key;
        var presenter = new StudioRecordingQc(action => action(), rows.Add, Label,
            () => CultureInfo.InvariantCulture, new RecordedClipQcQueue().EnqueueOnWorker);
        await presenter.PublishedAsync(path, null, reportError: result.ReportError);
        Assert.Equal(["ClipQcQueued", "QcChecking", "QcPassed"], rows.Select(row => row.TitleKey));
        Assert.All(rows, row =>
        {
            Assert.Equal(path, row.FilePath);
            Assert.False(row.ReportFiles.HasRecordingReport);
            Assert.Null(row.ReportFiles.ResolveArtifact("recording-report"));
        });
        var final = rows[^1];
        Assert.Equal(TelemetrySeverity.Caution, final.Severity);
        Assert.Contains("Report failure " + path + " " + result.ReportError, final.Warnings);
        var translated = final.Relocalize(key => key == "DsReportWriteFailed" ? "Warning {0}" : key, CultureInfo.InvariantCulture);
        Assert.Contains("Warning " + path, translated.Warnings);
        Assert.False(translated.ReportFiles.HasRecordingReport);
        Assert.Equal(12, final.MovResult!.DecodedVideoFrames);
        Assert.Equal(12 * 1920, final.MovResult.DecodedAudioSampleFrames);
        Assert.True(File.Exists(final.ReportFiles.FrameMd5));
        Assert.True(File.Exists(final.ReportFiles.QcToolsReport));
        Assert.Contains(final.MovResult.Warnings, w => w.Contains(result.ReportError, StringComparison.Ordinal));
        Assert.DoesNotContain(final.MovResult.Warnings, w => w.Contains("Could not read", StringComparison.Ordinal));
        Assert.Equal(prior, await File.ReadAllTextAsync(path + ".encoding.json", token));
        Assert.Equal("foreign report", await File.ReadAllTextAsync(NativeCaptureReport.PathFor(path), token));
    }

    [Fact]
    public void DelayedFailureKeepsItsOwnMediaAndDoesNotReplaceANewerSelection()
    {
        var history = new QcSessionHistory();
        var callbacks = new Queue<Action>();
        var rendered = new List<QcSessionHistoryEntry>();
        var presenter = new StudioRecordingQc(callbacks.Enqueue, row =>
        {
            if (history.RecordBackground(row, rendered.LastOrDefault()?.Id, false))
                rendered.Add(row);
        }, key => key, () => CultureInfo.InvariantCulture, (_, _) => throw new InvalidOperationException("Unexpected QC"));
        var first = presenter.Started("first.mkv");
        var second = presenter.Started("second.mkv");
        callbacks.Dequeue()();
        callbacks.Dequeue()();
        Assert.Equal(first, Assert.Single(rendered));
        rendered.Add(second); // The operator selects clip two before the failure arrives.
        presenter.Failed(first, new IOException("report conflict"), "first.mp4");
        Assert.Single(callbacks)();
        Assert.Equal(2, history.Entries.Count);
        Assert.Equal([first, second], rendered);
        Assert.Equal(second, history.Find(second.Id));
        var result = Assert.IsType<QcSessionHistoryEntry>(history.Find(first.Id));
        Assert.Equal((first.CheckedAt, "first.mp4", "RecordingFailed", "report conflict"),
            (result.CheckedAt, result.FilePath, result.TitleKey, result.Summary));
    }

    [Fact]
    public async Task QueueFailureKeepsTheCameraReportErrorAndDoesNotEnableAnOlderReport()
    {
        var rows = new List<QcSessionHistoryEntry>();
        var check = new StudioRecordingQc(action => action(), rows.Add, key => key, () => CultureInfo.InvariantCulture,
            (_, _) => throw new IOException("Queue unavailable"));
        await check.PublishedAsync("camera.mp4", null, reportError: "Report conflict");
        var failure = Assert.Single(rows);
        Assert.Equal("QcFailed", failure.TitleKey);
        Assert.Equal("Report conflict" + Environment.NewLine + "Queue unavailable", failure.Summary);
        Assert.Equal(failure.Summary, failure.Relocalize(key => key, CultureInfo.InvariantCulture).Summary);
        Assert.Null(failure.ReportFiles.ResolveArtifact("recording-report"));
    }

    [Fact]
    public async Task ReservationFailureKeepsThePublishedPathAndCaptureEvidence()
    {
        var rows = new List<QcSessionHistoryEntry>();
        var check = new StudioRecordingQc(action => action(), rows.Add, key => key, () => CultureInfo.InvariantCulture,
            (_, _) => throw new IOException("Queue unavailable"));
        var capture = new QcCaptureLog("test", "", "", "", "", default, default,
            new(1, 1600, "", 16, "", 720, 486), 1, 0, 0, 0, 1, null, null, []);
        await check.PublishedAsync("published.mov", capture);
        var failure = Assert.Single(rows);
        Assert.Equal(("published.mov", "QcFailed", "Queue unavailable"), (failure.FileName, failure.TitleKey, failure.Summary));
        Assert.Same(capture, failure.CaptureLog);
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
        var rows = new System.Collections.Concurrent.ConcurrentQueue<QcSessionHistoryEntry>();
        var queue = new RecordedClipQcQueue();
        var check = new StudioRecordingQc(action => action(), rows.Enqueue, key => key, () => CultureInfo.InvariantCulture,
            queue.EnqueueOnWorker);
        var failure = check.PublishedAsync(Path.Combine(folder.FullName, missing), null);
        var success = check.PublishedAsync(valid, null);
        await Task.WhenAll(failure, success).WaitAsync(TestContext.Current.CancellationToken);

        var first = rows.Where(row => row.FileName == missing).ToArray();
        var next = rows.Where(row => row.FilePath == valid).ToArray();
        Assert.Equal(["ClipQcQueued", "QcChecking", "QcFailed"], first.Select(row => row.TitleKey));
        Assert.Equal(["ClipQcQueued", "QcChecking", "DvCheckPassed"], next.Select(row => row.TitleKey));
        Assert.NotEqual(Assert.Single(first.Select(row => row.Id).Distinct()), Assert.Single(next.Select(row => row.Id).Distinct()));
        Assert.Equal(TelemetrySeverity.Danger, first[2].Severity);
        Assert.False(string.IsNullOrWhiteSpace(first[2].Summary));
        Assert.Equal(1, next[2].DvReport!.Analysis.Frames);
        Assert.Equal(0, queue.Count);
    }
}
