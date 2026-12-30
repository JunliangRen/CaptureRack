using System.Collections.Concurrent;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfReceiverClipTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly RfRecording Iq = new(null, new(0, "fixture", null, null, null),
        false, 1_500_000, false, RfFileFormat.Raw);
    private readonly TaskCompletionSource<Action<byte[], int>> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose() => folder.Delete(true);

    private void Read(Action<byte[], int> consume, CancellationToken token)
    {
        opened.SetResult(consume);
        token.WaitHandle.WaitOne();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task EachHostWritesOnlyTheBlocksBetweenAttachmentAndStop(bool native, bool iq)
    {
        var input = iq ? Iq : new RfRecording(new("fixture", "ADC", 1, 2, null), null, false, 0, false, RfFileFormat.Raw);
        var session = new RfCaptureSession(_ => throw new InvalidOperationException(), null, Read);
        var meter = new RfReceiverReadings(input.HardwareRate);
        await using var monitor = native ? null : new RfReceiverMonitor(input, null, Read);
        var preview = native ? session.StartPreviewAsync(input,
            token => session.ReadReceiverAsync(() => null, meter.Report, token)) : Task.CompletedTask;
        var history = native ? session.ClipHistory : new RfClipHistory();
        var entries = new ConcurrentQueue<RfClipEntry>();
        history.Changed += entries.Enqueue;
        try
        {
            var send = await opened.Task.WaitAsync(Timeout, Stop);
            for (int i = 1; i <= 2; i++)
            {
                // Cross the meter deadline before inserting an unrecorded sample between clips.
                await Task.Delay(20, Stop);
                send([0, 0], 2);
                Assert.Equal(i == 1 ? 1 : 5, (monitor?.Latest ?? meter.Latest)?.Frames);
                if (i == 1)
                {
                    await CheckDirectoryConflict(session, monitor, input);
                    entries.Clear();
                }
                string target = Path.Combine(folder.FullName, $"take-{i}", "clips");
                Assert.False(Directory.Exists(target));
                string prefix = Path.Combine(target, $"segment-{i}");
                var attached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnChanged(RfClipEntry entry)
                {
                    if (entry.Stage == RfClipStage.Recording) attached.TrySetResult();
                }
                history.Changed += OnChanged;
                var clip = monitor?.StartClip(prefix, createDirectory: true);
                var recording = clip == null
                    ? session.RecordAsync(false, input, prefix, null, () => null, _ => { })
                    : history.ObserveAsync(clip, iq);
                await attached.Task.WaitAsync(Timeout, Stop);
                history.Changed -= OnChanged;
                byte[] expected = [.. Enumerable.Repeat<byte>(64, 6 * i)];
                send([.. expected], expected.Length);
                if (clip == null) session.StopRecording();
                else await clip.StopAsync().WaitAsync(Timeout, Stop);
                await recording.WaitAsync(Timeout, Stop);
                await session.HistoryIdle.WaitAsync(Timeout, Stop);
                var entry = history.Latest!;
                Assert.Equal(3 * i, entry.InputSamples);
                Assert.Equal(entry.InputSamples, entry.Report?.WrittenSamples);
                Assert.Equal(prefix + input.Suffix, entry.Report?.MediaPath);
                Assert.Equal(entry.Path + (iq ? ".json" : ".fifo.json"), entry.Report?.SourceReportPath);
                Assert.Equal(expected, await File.ReadAllBytesAsync(entry.Path, Stop));
            }
            Assert.Equal(2, entries.Select(e => e.Id).Distinct().Count());
            foreach (var group in entries.GroupBy(e => e.Id))
            {
                Assert.Equal(0, group.First().InputSamples);
                Assert.Equal([RfClipStage.Opening, RfClipStage.Recording, RfClipStage.Finalizing, RfClipStage.Saved],
                    group.Select(e => e.Stage));
            }
        }
        finally
        {
            await session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None);
            await preview.WaitAsync(Timeout, CancellationToken.None);
        }
    }

    private async Task CheckDirectoryConflict(RfCaptureSession session, RfReceiverMonitor? monitor, RfRecording input)
    {
        string conflict = Path.Combine(folder.FullName, "occupied");
        await File.WriteAllTextAsync(conflict, "prior", Stop);
        string rejected = Path.Combine(conflict, "segment");
        if (monitor == null)
        {
            await Assert.ThrowsAnyAsync<IOException>(() => session.RecordAsync(false, input, rejected, null,
                () => null, _ => { }).WaitAsync(Timeout, Stop));
            await session.HistoryIdle.WaitAsync(Timeout, Stop);
            Assert.True(session.PreviewActive);
            Assert.False(session.RecordingActive);
            Assert.Equal(RfClipStage.Failed, session.ClipHistory.Latest?.Stage);
            Assert.Null(session.ClipHistory.Latest?.Report);
        }
        else
        {
            var failed = monitor.StartClip(rejected, createDirectory: true);
            await Assert.ThrowsAnyAsync<IOException>(() => failed.Completion.WaitAsync(Timeout, Stop));
            Assert.False(monitor.Completion.IsCompleted);
            Assert.False(failed.OwnsMedia);
        }
        Assert.Equal("prior", await File.ReadAllTextAsync(conflict, Stop));
    }

    [Fact]
    public async Task DirectFirstSampleMarksRecordingEvenIfPresentationFails()
    {
        var failure = new InvalidOperationException("measurement handler failed");
        var sample = new RfMeasurement(12, 128, new(0, 0, 0, 0, []), null);
        var session = new RfCaptureSession(_ => throw new InvalidOperationException(),
            (_, _, _, _, report, _) => { report(sample); return null; });
        var stages = new ConcurrentQueue<RfClipStage>();
        session.ClipHistory.Changed += entry => stages.Enqueue(entry.Stage);
        var recording = session.RecordAsync(false, Iq, Path.Combine(folder.FullName, "direct"), null,
            () => null, _ => throw failure);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => recording.WaitAsync(Timeout, Stop)));
        await session.HistoryIdle.WaitAsync(Timeout, Stop);
        Assert.Equal([RfClipStage.Opening, RfClipStage.Recording, RfClipStage.Finalizing, RfClipStage.Failed], stages);
        Assert.Equal(sample.Frames, session.ClipHistory.Latest?.InputSamples);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailureBeforeAttachReleasesReceiverAndDoesNotClaimExistingReport(bool createDirectory)
    {
        await using var monitor = new RfReceiverMonitor(Iq, null, Read);
        var send = await opened.Task.WaitAsync(Timeout, Stop);
        await Task.Delay(20, Stop);
        send([0, 0], 2);
        var prefix = Path.Combine(folder.FullName, "sub", "sample");
        string report = prefix + Iq.Suffix + ".json";
        if (createDirectory)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(prefix)!);
            await File.WriteAllTextAsync(report, "prior", Stop);
        }
        var failed = monitor.StartClip(prefix, createDirectory);
        var error = await Assert.ThrowsAnyAsync<IOException>(() => failed.Ready.WaitAsync(Timeout, Stop));
        Assert.Same(error, await Assert.ThrowsAnyAsync<IOException>(() => failed.Completion.WaitAsync(Timeout, Stop)));
        Assert.False(failed.OwnsReport);
        Assert.False(failed.OwnsMedia);
        await failed.StopAsync().WaitAsync(Timeout, Stop);
        if (createDirectory) Assert.Equal("prior", await File.ReadAllTextAsync(report, Stop));
        var next = monitor.StartClip(Path.Combine(folder.FullName, "new", "retry"), createDirectory: true);
        await next.Ready.WaitAsync(Timeout, Stop);
        send([0, 64], 2);
        await next.StopAsync().WaitAsync(Timeout, Stop);
        await next.Completion.WaitAsync(Timeout, Stop);
        Assert.True(next.OwnsReport);
        Assert.True(next.OwnsMedia);
        Assert.False(monitor.Completion.IsCompleted);
    }
}
