using System.Text.Json;
using CaptureRack.Recording;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfClipHistoryTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingRampDoesNotHoldTheReceiverOrBlockAnOrdinaryClip(bool failFirst)
    {
        var queue = new RfRampVerificationQueue();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (_, first) = queue.Enqueue(async () =>
        {
            await release.Task;
            if (failFirst) throw new InvalidDataException("first check failed");
        });
        var path = Path.Combine(folder.FullName, "second.s16");
        var qc = new RfRampQc(path, false, null, new(40, 0, 1021));
        var bytes = Enumerable.Range(0, 40).SelectMany(i => BitConverter.GetBytes((short)((i - 512) << 6))).ToArray();
        await File.WriteAllBytesAsync(path + ".partial", bytes, Stop);
        var clip = new RfReceiverClip(path) { OwnsMedia = true };
        clip.Attached.SetResult();
        var history = new RfClipHistory();
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stages = new List<RfClipStage>();
        history.Changed += entry =>
        {
            stages.Add(entry.Stage);
            if (entry.Stage == RfClipStage.Queued) queued.TrySetResult();
        };
        clip.Begin(() => qc, () => clip.Detached.TrySetResult(), queue);
        var observing = history.ObserveAsync(clip, false);
        try
        {
            await queued.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop);
            await clip.StopAsync().WaitAsync(TimeSpan.FromSeconds(10), Stop);
            Assert.False(File.Exists(path));
            Assert.False(queue.Completion.IsCompleted);
            var raw = new RfReceiverClip(Path.Combine(folder.FullName, "third.s16"));
            raw.Begin(() => null, () => raw.Detached.TrySetResult(), queue);
            await raw.Completion.WaitAsync(TimeSpan.FromSeconds(10), Stop);
            Assert.Null(await raw.WriterFinished.Task);
        }
        finally { release.TrySetResult(); }
        if (failFirst) await Assert.ThrowsAsync<InvalidDataException>(() => first);
        else await first;
        await observing.WaitAsync(TimeSpan.FromSeconds(10), Stop);
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10), Stop);
        Assert.Equal([RfClipStage.Opening, RfClipStage.Recording, RfClipStage.Finalizing,
            RfClipStage.Queued, RfClipStage.Verifying, RfClipStage.Saved], stages);
        Assert.Equal(40, (await clip.WriterFinished.Task)?.VerifiedSamples);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, Stop));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateRampResultOnlyUpdatesItsOwnClip(bool fail)
    {
        var history = new RfClipHistory();
        var changed = new List<RfClipEntry>();
        history.Changed += changed.Add;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new RfReceiverClip(Path.Combine(folder.FullName, "one.s16")) { OwnsMedia = true, OwnsReport = true };
        var qc = new RfRampQc(first.Path, false, null, new(40, 0, 1021));
        var check = new RfRampCheck(new(), qc, async file =>
        {
            await done.Task.WaitAsync(Stop);
            file.VerifyAndPublish();
        });
        first.Completion = check.Result;
        first.Attached.SetResult();
        first.Detached.SetResult();
        first.WriterFinished.SetResult(check);
        var observing = history.ObserveAsync(first, false);
        Assert.Equal(RfClipStage.Verifying, history.Latest!.Stage);
        Guid firstId = history.Latest.Id;
        var second = new RfReceiverClip(Path.Combine(folder.FullName, "two.cu8")) { OwnsMedia = true };
        second.Attached.SetResult();
        var other = history.ObserveAsync(second, true);
        var active = history.Latest!;
        Assert.Equal((RfClipStage.Recording, 0L), (active.Stage, active.InputSamples));
        var firstMedia = first.Path + (fail ? ".partial" : "");
        var bytes = Enumerable.Range(0, 40).SelectMany(i => BitConverter.GetBytes((short)((i - 512) << 6))).ToArray();
        if (fail) bytes[74] ^= 1;
        File.WriteAllBytes(first.Path + ".partial", bytes);
        File.WriteAllText(first.Path + ".fifo.json", """{"InputSamples":40,"WrittenSamples":40,"ValidIntervals":2,"DroppedSamples":0}""");
        done.SetResult();
        await observing.WaitAsync(Stop);
        Assert.Equal(active, history.Latest);
        var result = changed.Last(e => e.Id == firstId);
        Assert.Equal(firstMedia, result.Path);
        Assert.Equal((40L, 40L), (result.Report!.InputSamples, result.Report.WrittenSamples));
        Assert.Contains(fail ? "verification failed" : "verified 40", result.Report.Details);
        if (fail) Assert.Contains("Ramp verification failed", result.Status);
        File.WriteAllText(second.Path + ".json", """{"ReceivedIqPairs":12,"AcceptedIqPairs":12,"WrittenIqPairs":12}""");
        second.OwnsReport = true;
        File.WriteAllBytes(second.Path, new byte[24]);
        second.Detached.SetResult();
        second.WriterFinished.SetResult(null);
        await other.WaitAsync(Stop);
        Assert.Equal(active.Id, history.Latest!.Id);
        Assert.Equal(second.Path, history.Latest.Path);
        Assert.Equal(12, history.Latest.InputSamples);
        Assert.Contains("Device-side loss unavailable", history.Latest.Status);
        first.Finish();
        second.Finish();
    }

    [Theory]
    [InlineData(0, 0, false, "unavailable")]
    [InlineData(2, 0, false, "observed 0 dropped")]
    [InlineData(2, 0, true, "incomplete telemetry")]
    [InlineData(2, 15, true, "observed 15 dropped samples (incomplete telemetry)")]
    public void FifoSummaryDistinguishesMissingIncompleteAndMeasuredIntervals(int intervals, int lost, bool incomplete, string expected)
    {
        string path = Path.Combine(folder.FullName, "clip.ldf");
        File.WriteAllText(path + ".fifo.json", JsonSerializer.Serialize(new
        {
            InputSamples = 40,
            WrittenSamples = 10,
            ValidIntervals = intervals,
            DroppedSamples = lost,
            MissedIntervals = incomplete
        }));
        var result = RfClipReport.Read(path, false, false, null, null);
        Assert.Contains(expected, result.Summary);
        Assert.Equal((40L, 10L), (result.InputSamples, result.WrittenSamples));
        Assert.Null(result.MediaPath);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RtlHistoryReadsOnlyTheSidecarCreatedByThisCapture(bool collide, bool disconnect)
    {
        var request = new RfRecording(null, new(0, "test", null, null, null), false, 1_500_000, false, RfFileFormat.Raw);
        string prefix = Path.Combine(folder.FullName, "segment");
        string path = prefix + request.Suffix;
        var clip = new RfReceiverClip(path);
        var history = new RfClipHistory();
        const string foreign = """{"ReceivedIqPairs":99999,"WrittenIqPairs":99999,"Owner":"another recording"}""";
        clip.Begin(() =>
        {
            request.RecordSamples(prefix, null, clip.Measure, clip.Token, (enqueue, _) =>
            {
                clip.OwnsMedia = true;
                clip.Attached.TrySetResult();
                enqueue(new byte[128], 128);
                if (collide) File.WriteAllText(path + ".json", foreign);
                if (disconnect) throw new IOException("simulated receiver disconnect");
            }, reportOpened: () => clip.OwnsReport = true);
            return null;
        }, () => clip.Detached.TrySetResult(), new());
        await history.ObserveAsync(clip, true).WaitAsync(TimeSpan.FromSeconds(10), Stop);
        var entry = Assert.IsType<RfClipEntry>(history.Latest);
        var report = Assert.IsType<RfClipReport>(entry.Report);
        Assert.Equal(disconnect ? path + ".partial" : path, report.MediaPath);
        Assert.Equal(128, new FileInfo(report.MediaPath!).Length);
        Assert.Equal(collide || disconnect ? RfClipStage.Failed : RfClipStage.Saved, entry.Stage);
        if (disconnect) Assert.Contains("simulated receiver disconnect", entry.Error);
        if (collide)
        {
            Assert.Null(report.SourceReportPath);
            Assert.Null(report.InputSamples);
            Assert.Null(report.WrittenSamples);
            Assert.DoesNotContain("another recording", report.Details);
            Assert.Equal(foreign, await File.ReadAllTextAsync(path + ".json", Stop));
        }
        else
        {
            Assert.Equal(64, entry.InputSamples);
            Assert.Equal(path + ".json", report.SourceReportPath);
            Assert.Equal(64, report.InputSamples);
            Assert.Equal(64, report.WrittenSamples);
        }
    }

    [Fact]
    public async Task OpeningCollisionDoesNotAttributeExistingFileOrReportsToNewClip()
    {
        string path = Path.Combine(folder.FullName, "existing.cu8");
        File.WriteAllBytes(path, [1, 2]);
        var failure = new IOException("already exists");
        var clip = new RfReceiverClip(path) { Completion = Task.FromException(failure) };
        clip.Attached.SetException(failure);
        var history = new RfClipHistory();
        await history.ObserveAsync(clip, true);
        Assert.Equal(RfClipStage.Failed, history.Latest!.Stage);
        Assert.Null(history.Latest.Report);
        Assert.Contains("already exists", history.Latest.Status);
        clip.Finish();
    }

    [Fact]
    public void DistinguishVerifiedDataFromPublicationFailureAndIgnoreForeignRampReport()
    {
        string path = Path.Combine(folder.FullName, "clip.flac");
        File.WriteAllBytes(path + ".partial", []);
        File.WriteAllText(path + ".ramp.json", """{"VerifiedFileSamples":99999}""");
        var result = RfClipReport.Read(path, false, true, 12, new IOException("report exists"));
        Assert.Equal(path + ".partial", result.MediaPath);
        Assert.Contains("ramp verified 12", result.Summary);
        Assert.Contains("report exists", result.Details);
        Assert.DoesNotContain("99999", result.Details);
        Assert.Null(result.WrittenSamples);
    }

    [Fact]
    public void MalformedFifoReportAndNoOwnedMediaLeaveCountsAndPathUnknown()
    {
        string path = Path.Combine(folder.FullName, "existing.s16");
        File.WriteAllBytes(path, [0, 1]);
        File.WriteAllText(path + ".fifo.json", "{");
        var result = RfClipReport.Read(path, false, false, null, new IOException("output exists"), ownsMedia: false);
        Assert.Null(result.InputSamples);
        Assert.Null(result.WrittenSamples);
        Assert.Null(result.MediaPath);
        Assert.Contains("FIFO loss unavailable", result.Summary);
        Assert.Contains("output exists", result.Details);
    }

    [Theory]
    [InlineData(false, RfFileFormat.Raw, 1, 80_000_000)]
    [InlineData(true, RfFileFormat.Flac, 1, 20_000_000)]
    [InlineData(true, RfFileFormat.Ldf, 4, 5_000_000)]
    public void SpaceWarningUsesSavedRateAndTenMinuteBoundary(bool halfRate, RfFileFormat format, int decimation, long bytesPerSecond)
    {
        var input = new RfRecording(new("usb", "test", 0, 0, null), null, halfRate, 0, false, format, SoftwareDecimation: decimation);
        CheckRate(input, bytesPerSecond);
        CheckRate(new(null, new(0, "RTL", null, null, null), false, 100, false, RfFileFormat.Raw, RtlSampleRate: 1_024_000), 2_048_000);
    }

    private static void CheckRate(RfRecording input, long bytesPerSecond)
    {
        ulong threshold = (ulong)(600 * bytesPerSecond);
        Assert.Equal(600d, input.EstimatedSecondsRemaining(threshold));
        Assert.Equal(SpaceWarning.None, input.Capacity(threshold).MeasureVolume(threshold)!.Value.Warning);
        Assert.Equal(SpaceWarning.Danger, input.Capacity(threshold - 1).MeasureVolume(threshold)!.Value.Warning);
    }

    [Fact]
    public async Task SlowVolumeProbeCoalescesEditsAndDropsObsoleteResults()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queried = new List<string>();
        var space = new RecordingFolderSpace(path =>
        {
            queried.Add(path);
            if (path == "old")
            {
                started.SetResult();
                release.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop).GetAwaiter().GetResult();
                return 999;
            }
            throw new IOException("offline");
        });
        var displayed = new List<(string, ulong?)>();
        void Display(string path, ulong? bytes) => displayed.Add((path, bytes));
        var pending = space.RefreshAsync("old", Display);
        try
        {
            await started.Task.WaitAsync(Stop);
            await space.RefreshAsync("ignored", Display);
            await space.RefreshAsync("selected", Display);
            Assert.Empty(displayed);
        }
        finally
        {
            release.TrySetResult();
            await pending.WaitAsync(Stop);
        }
        Assert.Equal(["old", "selected"], queried);
        Assert.Equal(("selected", null), Assert.Single(displayed));
    }

    [Fact]
    public async Task ClearingTheDestinationSuppressesTheOutstandingVolume()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new RecordingFolderProbe<(ulong Available, ulong Total)>(_ =>
        {
            started.TrySetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop).GetAwaiter().GetResult();
            return (42, 100);
        });
        var displayed = new List<string>();
        var old = probe.RefreshAsync("previous", (path, _) => displayed.Add(path));
        try
        {
            await started.Task.WaitAsync(Stop);
            probe.Clear();
        }
        finally
        {
            release.TrySetResult();
            await old.WaitAsync(Stop);
        }
        Assert.Empty(displayed);
        await probe.RefreshAsync("current", (path, result) =>
        {
            Assert.Equal((42UL, 100UL), result);
            displayed.Add(path);
        });
        Assert.Equal("current", Assert.Single(displayed));
    }

    [Fact]
    public void NewFolderUsesItsExistingVolumeAndFilesHaveNoCapacity()
    {
        string path = Path.Combine(folder.FullName, "new", "folder");
        var volume = RecordingFolderSpace.QueryVolume(path);
        Assert.True(volume is { AvailableBytes: > 0, TotalBytes: > 0 });
        Assert.True(volume.Value.TotalBytes >= volume.Value.AvailableBytes);
        Assert.Equal(RecordingFolderSpace.QueryVolume(folder.FullName)?.TotalBytes, volume.Value.TotalBytes);
        Assert.False(Directory.Exists(path));
        File.WriteAllText(Path.Combine(folder.FullName, "new"), "file");
        Assert.Null(RecordingFolderSpace.AvailableBytes(path));
        Assert.Null(RecordingFolderSpace.AvailableBytes("relative"));
    }

    public void Dispose() => folder.Delete(true);
}
