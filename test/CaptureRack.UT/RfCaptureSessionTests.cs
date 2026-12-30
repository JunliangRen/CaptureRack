using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.UT;

public sealed class RfCaptureSessionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly RfRecording Ramp = new(new RfUsbDevice("test", "Simulated", 1, 2, null),
        null, false, 0, false, RfFileFormat.Raw, TestRamp: true);

    // Only the USB read is simulated. Metering, fan-out, bounded file writer, reports and QC are real.
    private sealed class Receiver : IDisposable
    {
        private readonly AutoResetEvent requestBlock = new(false);
        public int Opens;
        public int Releases;
        public readonly Channel<RfMeasurement> Meter = Channel.CreateUnbounded<RfMeasurement>();

        public void Read(Action<byte[], int> deliver, CancellationToken stop)
        {
            Interlocked.Increment(ref Opens);
            var words = Enumerable.Range(0, 1021).Select(code => (short)((code - 512) << 6)).ToArray();
            var block = MemoryMarshal.AsBytes(words.AsSpan()).ToArray();
            try
            {
                WaitHandle[] signals = [stop.WaitHandle, requestBlock];
                while (WaitHandle.WaitAny(signals) == 1)
                    deliver(block, block.Length);
            }
            finally { Interlocked.Increment(ref Releases); }
        }

        public async Task AdvanceUntil(Task observation)
        {
            // A lifecycle check requests a few blocks, even if the writer or test continuation is descheduled.
            // Space requests across the deadline so the meter clock can advance while a recording attaches.
            const int maximumBlocks = 64;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(Timeout);
            for (int i = 0; i < maximumBlocks && !observation.IsCompleted; i++)
            {
                timeout.Token.ThrowIfCancellationRequested();
                requestBlock.Set();
                await Task.WhenAny(observation, Task.Delay(Timeout / maximumBlocks, timeout.Token));
            }
            await observation.WaitAsync(timeout.Token);
        }

        public async Task<RfMeasurement> NextReading()
        {
            while (Meter.Reader.TryRead(out _)) { }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(Timeout);
            var next = Meter.Reader.ReadAsync(timeout.Token).AsTask();
            await AdvanceUntil(next);
            return await next;
        }

        public void Dispose() => requestBlock.Dispose();
    }

    [Fact]
    public async Task ConsecutiveClipsUseOnePreviewAndIndependentCountersWhileVerificationIsPending()
    {
        var directory = Directory.CreateTempSubdirectory();
        using var receiver = new Receiver();
        var releaseQc = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var verifying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobs = new List<(RfRampQc Qc, Task Result)>();
        int verificationCount = 0;
        async Task VerifyFile(RfRampQc qc)
        {
            Interlocked.Increment(ref verificationCount);
            verifying.TrySetResult();
            // The owner releases this gate in finally, including when an assertion or sample wait fails.
            await releaseQc.Task.WaitAsync(TestContext.Current.CancellationToken);
            await Task.Run(qc.VerifyAndPublish);
        }
        var session = new RfCaptureSession(VerifyFile,
            (_, _, _, _, _, _) => throw new InvalidOperationException("Opened another receiver"), receiver.Read);
        session.VerificationQueued += (qc, _, result) => jobs.Add((qc, result));
        var preview = session.StartPreviewAsync(Ramp, token => session.ReadReceiverAsync(
            () => null, m => receiver.Meter.Writer.TryWrite(m), token));
        async Task<RfRampQc> Take(string name)
        {
            var firstReading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var recording = session.RecordAsync(false, Ramp, Path.Combine(directory.FullName, "new", "child", name),
                null, () => null, m => firstReading.TrySetResult());
            await receiver.AdvanceUntil(Task.WhenAny(firstReading.Task, recording));
            if (recording.IsCompleted) await recording;
            Assert.True(firstReading.Task.IsCompletedSuccessfully);
            session.StopRecording();
            await recording.WaitAsync(Timeout);
            return jobs[^1].Qc;
        }
        try
        {
            var initial = await receiver.NextReading();
            var first = await Take("A");
            await verifying.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
            var afterFirst = await receiver.NextReading();
            Assert.True(afterFirst.Frames > initial.Frames);
            var second = await Take("B");
            Assert.False(File.Exists(first.FinalPath));
            Assert.True(File.Exists(first.FinalPath + ".partial"));
            var afterSecond = await receiver.NextReading();
            Assert.True(afterSecond.Frames > afterFirst.Frames);
            Assert.True(afterSecond.A.NegativeClips > afterFirst.A.NegativeClips);
            Assert.Equal(1, receiver.Opens);
            Assert.Equal(0, receiver.Releases);

            Assert.Equal(1, Volatile.Read(ref verificationCount));
            Assert.False(jobs[0].Result.IsCompleted);
            Assert.False(jobs[1].Result.IsCompleted);
            releaseQc.SetResult();
            await Task.WhenAll(jobs.Select(job => job.Result)).WaitAsync(Timeout, TestContext.Current.CancellationToken);
            await session.HistoryIdle.WaitAsync(Timeout, TestContext.Current.CancellationToken);
            Assert.Equal(second.FinalPath, session.ClipHistory.Latest?.Path);
            Assert.Equal(second.FileSamples, session.ClipHistory.Latest?.RampFileSamples);
            Assert.Contains("VerifiedFileSamples", session.ClipHistory.Latest?.Report?.Details);
            var a = Verify(first);
            var b = Verify(second);
            Assert.Equal(a.Id, b.Id);
            Assert.True(a.Start > 0 && b.Start >= a.Start + first.FileSamples);
        }
        finally
        {
            releaseQc.TrySetResult();
            session.StopRecording();
            // Let capture release the temporary files before deleting the directory.
            await session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None);
            await preview.WaitAsync(Timeout, CancellationToken.None);
            directory.Delete(true);
        }
        Assert.Equal(1, receiver.Releases);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrdinaryClipsKeepTheirOwnReportWhileTheReceiverAndMeterContinue(bool iq)
    {
        var folder = Directory.CreateTempSubdirectory();
        using var receiver = new Receiver();
        var request = iq ? new RfRecording(null, new(0, "fixture", null, null, null), false, 1_500_000, false, RfFileFormat.Raw)
            : Ramp with { TestRamp = false };
        var session = new RfCaptureSession(_ => throw new InvalidOperationException("Unexpected ramp QC"),
            (_, _, _, _, _, _) => throw new InvalidOperationException("Receiver reopened"), receiver.Read);
        var changes = new System.Collections.Concurrent.ConcurrentQueue<RfClipEntry>();
        session.ClipHistory.Changed += changes.Enqueue;
        var meter = receiver.Meter.Writer;
        var preview = session.StartPreviewAsync(request, token =>
            session.ReadReceiverAsync(() => null, m => meter.TryWrite(m), token));
        try
        {
            await receiver.NextReading();
            foreach (var name in new[] { "first", "second" })
            {
                var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var clip = session.RecordAsync(false, request, Path.Combine(folder.FullName, name), null, () => null,
                    _ => first.TrySetResult());
                await receiver.AdvanceUntil(Task.WhenAny(first.Task, clip));
                Assert.True(first.Task.IsCompletedSuccessfully);
                session.StopRecording();
                await clip.WaitAsync(Timeout, TestContext.Current.CancellationToken);
                Assert.True((await receiver.NextReading()).Frames > 0);
            }
            await session.HistoryIdle.WaitAsync(Timeout, TestContext.Current.CancellationToken);
            var segments = changes.GroupBy(e => e.Id).ToArray();
            Assert.Equal(2, segments.Length);
            foreach (var segment in segments)
            {
                Assert.Equal([RfClipStage.Opening, RfClipStage.Recording, RfClipStage.Finalizing, RfClipStage.Saved],
                    segment.Select(e => e.Stage));
                Assert.Equal(0, segment.First().InputSamples);
                var entry = segment.Last();
                Assert.Equal(iq, entry.IsIq);
                Assert.Equal(entry.Path, entry.Report?.MediaPath);
                Assert.Equal(entry.Path + (iq ? ".json" : ".fifo.json"), entry.Report!.SourceReportPath);
                Assert.True(entry.InputSamples > 0);
                Assert.Equal(new FileInfo(entry.Path).Length / 2, entry.Report!.WrittenSamples);
                Assert.Equal(entry.InputSamples, entry.Report.WrittenSamples);
            }
            Assert.Equal(segments[1].Key, session.ClipHistory.Latest?.Id);
            Assert.Equal(1, receiver.Opens);
        }
        finally
        {
            session.StopRecording();
            await session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None);
            await preview.WaitAsync(Timeout, CancellationToken.None);
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefusedDirectRecordingCannotImportAnEarlierReport(bool iq)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var request = iq ? new RfRecording(null, new(0, "fixture", null, null, null), false, 1_500_000, false, RfFileFormat.Raw)
                : Ramp with { TestRamp = false };
            string prefix = Path.Combine(folder.FullName, "occupied");
            string sidecar = prefix + request.Suffix + (iq ? ".json" : ".fifo.json");
            await File.WriteAllTextAsync(sidecar, "prior report", TestContext.Current.CancellationToken);
            var session = new RfCaptureSession();
            await Assert.ThrowsAnyAsync<IOException>(() => session.RecordAsync(false, request, prefix, null, () => null, _ => { }));
            await session.StopForCloseAsync().WaitAsync(Timeout, TestContext.Current.CancellationToken);
            var entry = session.ClipHistory.Latest;
            Assert.Equal(RfClipStage.Failed, entry?.Stage);
            Assert.Null(entry!.Report);
            Assert.Equal("prior report", await File.ReadAllTextAsync(sidecar, TestContext.Current.CancellationToken));
            Assert.False(File.Exists(prefix + request.Suffix));
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DirectCaptureRejectsRelativeFoldersBeforeOpeningTheReceiver(bool ramp)
    {
        int calls = 0;
        var session = new RfCaptureSession(_ => throw new InvalidOperationException(),
            (_, _, _, _, _, _) => { calls++; return null; });
        var request = Ramp with { TestRamp = ramp };
        await Assert.ThrowsAsync<ArgumentException>(() => session.RecordAsync(false, request,
            Path.Combine("relative", "clip"), null, () => null, _ => { }));
        await session.HistoryIdle.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.False(session.RecordingActive);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task FileModeRejectsRecordingEvenWhenCalledOutsideTheView()
    {
        var session = new RfCaptureSession();
        Task Record(bool file) => session.RecordAsync(file, Ramp, "unused", null, () => null, _ => { });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Record(true));
        var playback = session.StartPreviewAsync(null, async stop =>
        {
            try { await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Record(false));
        Assert.False(session.RecordingActive);
        session.StopPreview();
        await playback.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.False(session.PreviewActive);
    }

    [Fact]
    public async Task CloseDuringDirectRecordingReleasesOnceAndRejectsNewCommands()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int releases = 0;
        var session = new RfCaptureSession(_ => throw new InvalidOperationException(), (_, _, _, _, _, stop) =>
        {
            entered.SetResult();
            Assert.True(stop.WaitHandle.WaitOne(Timeout));
            Interlocked.Increment(ref releases);
            return null;
        });
        Task Record() => session.RecordAsync(false, Ramp, Path.Combine(Path.GetTempPath(), "unused"), null, () => null, _ => { });
        var recording = Record();
        Task close;
        try
        {
            await entered.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<InvalidOperationException>(Record);
        }
        finally
        {
            close = session.StopForCloseAsync();
        }
        await Task.WhenAll(recording, close, session.StopForCloseAsync()).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.False(session.RecordingActive);
        Assert.False(session.PreviewActive);
        Assert.Equal(1, releases);
        await Assert.ThrowsAsync<InvalidOperationException>(Record);
    }

    [Fact]
    public async Task ReceiverBelongsToOnePreviewAndOneConfiguration()
    {
        using var receiver = new Receiver();
        var ready = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new RfCaptureSession(_ => Task.CompletedTask,
            (_, _, _, _, _, _) => throw new InvalidOperationException(), receiver.Read);
        Task Read(CancellationToken token) => session.ReadReceiverAsync(() => null, _ => { }, token);
        var preview = session.StartPreviewAsync(Ramp, token =>
        {
            ready.SetResult(token);
            return Read(token);
        });
        var old = await ready.Task;
        try
        {
            Assert.Throws<InvalidOperationException>(() => { _ = Read(old); });
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.RecordAsync(false,
                Ramp with { Format = RfFileFormat.Flac }, "unused", null, () => null, _ => { }));
        }
        finally { session.StopPreview(); await preview.WaitAsync(Timeout, CancellationToken.None); }
        await session.StartPreviewAsync(Ramp, async token =>
        {
            Assert.Throws<InvalidOperationException>(() => { _ = Read(old); });
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.RecordAsync(false, Ramp,
                "unused", null, () => null, _ => { }));
        });
        Assert.Equal(1, receiver.Opens);
        Assert.Equal(1, receiver.Releases);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RampHistoryDistinguishesCorruptionFromAPublicationCollision(bool corrupt, bool collision)
    {
        var folder = Directory.CreateTempSubdirectory();
        var token = TestContext.Current.CancellationToken;
        string prefix = Path.Combine(folder.FullName, "ramp");
        string file = prefix + Ramp.Suffix;
        var session = new RfCaptureSession(null, (_, _, _, _, _, _) => new(file, false, null, new(40, 0, 1021)));
        var entries = new System.Collections.Concurrent.ConcurrentQueue<RfClipEntry>();
        session.ClipHistory.Changed += entries.Enqueue;
        try
        {
            var bytes = Enumerable.Range(0, 40).SelectMany(i => BitConverter.GetBytes((short)((i - 512) << 6))).ToArray();
            if (corrupt) bytes[32] ^= 1;
            await File.WriteAllBytesAsync(file + ".partial", bytes, token);
            await File.WriteAllTextAsync(file + ".fifo.json",
                """{"InputSamples":40,"WrittenSamples":40,"ValidIntervals":2,"DroppedSamples":0}""", token);
            if (collision) await File.WriteAllTextAsync(file + ".ramp.json", "previous clip", token);
            await session.RecordAsync(false, Ramp, prefix, null, () => null, _ => { });
            await session.StopForCloseAsync().WaitAsync(Timeout, token);
            Assert.True(session.HistoryIdle.IsCompletedSuccessfully);
            bool failed = corrupt || collision;
            Assert.Equal([RfClipStage.Queued, RfClipStage.Verifying, failed ? RfClipStage.Failed : RfClipStage.Saved],
                entries.Select(e => e.Stage));
            var last = session.ClipHistory.Latest!;
            Assert.All(entries, row =>
            {
                Assert.Equal(last.Id, row.Id);
                Assert.Equal(last.StartedAt, row.StartedAt);
                Assert.Equal(40, row.RampFileSamples);
            });
            var report = Assert.IsType<RfClipReport>(last.Report);
            Assert.Equal(file + (failed ? ".partial" : ""), report.MediaPath);
            Assert.Equal(file + ".fifo.json", report.SourceReportPath);
            Assert.Contains("FIFO observed 0", report.Details);
            Assert.Contains(corrupt ? "verification failed" : "verified 40", report.Details);
            Assert.Equal(!failed, report.Details.Contains("VerifiedFileSamples", StringComparison.Ordinal));
            if (corrupt) Assert.Contains("sample 16", last.Error);
            if (collision)
            {
                Assert.Contains("Publication failed", last.Error);
                Assert.DoesNotContain("previous clip", report.Details);
                Assert.Equal("previous clip", await File.ReadAllTextAsync(file + ".ramp.json", token));
            }
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task FailedVerificationDoesNotPoisonSubsequentFile()
    {
        var first = new RfRampQc(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()), false, null, new(1, 0, 1021));
        var second = first with { FinalPath = first.FinalPath + "-second" };
        var results = new List<(RfRampQc File, Task Result)>();
        var session = new RfCaptureSession(qc => qc == first
            ? Task.FromException(new InvalidDataException("Invalid first ramp")) : Task.CompletedTask,
            (_, prefix, _, _, _, _) => prefix == first.FinalPath ? first : second);
        session.VerificationQueued += (qc, _, result) => results.Add((qc, result));
        foreach (var file in new[] { first, second })
            await session.RecordAsync(false, Ramp, file.FinalPath, null, () => null, _ => { });
        await session.StopForCloseAsync();
        Assert.Equal(first, results[0].File);
        await Assert.ThrowsAsync<InvalidDataException>(() => results[0].Result);
        Assert.Equal(second, results[1].File);
        await results[1].Result;
    }

    private static (Guid Id, long Start) Verify(RfRampQc qc)
    {
        Assert.True(File.Exists(qc.FinalPath + ".ramp.json"));
        Assert.True(qc.FileSamples > 0);
        Assert.Equal(qc.FileSamples * 2, new FileInfo(qc.FinalPath).Length);
        using var json = JsonDocument.Parse(File.ReadAllBytes(qc.FinalPath + ".fifo.json"));
        var report = json.RootElement;
        Assert.Equal(qc.FileSamples, report.GetProperty("InputSamples").GetInt64());
        Assert.Equal(qc.FileSamples, report.GetProperty("WrittenSamples").GetInt64());
        Assert.Equal(qc.FileSamples / 1021, report.GetProperty("NegativeClips").GetInt64());
        Assert.Equal(0, report.GetProperty("PositiveClips").GetInt64());
        ValidationEvidence.Save(Path.GetFileName(qc.FinalPath), new { capture = report, verifiedSamples = qc.FileSamples });
        return (report.GetProperty("PreviewSessionId").GetGuid(), report.GetProperty("FirstPreviewSample").GetInt64());
    }
}
