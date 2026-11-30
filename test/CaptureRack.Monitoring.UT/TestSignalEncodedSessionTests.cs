using System.Text.Json;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class TestSignalEncodedSessionTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("capturerack-encoded-session-");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    public static bool HasMediaTools => QcReports.FindTools() is (not null, not null);

    public void Dispose() => directory.Delete(recursive: true);

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task EncodedAndRawClipsSharePreviewAndUseTheirOwnMediaAndReports()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.MultiChannel);
        var firstFrame = await NextPicture(session);
        var requested = Path.Combine(directory.FullName, "八声道.mkv");
        var earlierMedia = Path.ChangeExtension(requested, ".mov");
        var earlierLog = Path.ChangeExtension(requested, ".capture.json");
        await File.WriteAllTextAsync(earlierMedia, "earlier clip", Cancellation);
        await File.WriteAllTextAsync(earlierLog, "earlier QC", Cancellation);
        var encoded = session.StartRecording(requested, RecordingOutput.Ffv1);
        Assert.False(session.CanStartRecording);
        Assert.Throws<InvalidOperationException>(() => session.StartRecording(Path.Combine(directory.FullName, "busy.mov")));
        await Until(() => encoded.VideoFrames >= 6);
        var clip = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        Assert.True(File.Exists(clip.Path));
        Assert.Equal(Path.GetFileNameWithoutExtension(requested), Path.GetFileNameWithoutExtension(clip.Path));
        Assert.Equal(8, clip.Capture.Expected.AudioChannels);
        Assert.Equal(16, clip.Capture.Expected.AudioBits);
        Assert.Equal(clip.Capture.Expected.VideoFrames, clip.Capture.AudioPackets);
        Assert.Equal(0, clip.Capture.MissingVideoFrames);
        Assert.Null(clip.Capture.CaptureError);

        // QC follows the selected container while the next segment receives its own samples.
        var checking = clip.RunQcAsync(Cancellation);
        var raw = session.StartRecording(Path.Combine(directory.FullName, "raw.mov"));
        await Until(() => raw.VideoFrames >= 3);
        var next = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        var report = await checking;
        Assert.True(report.Status == QcStatus.Passed, report.Summary);
        Assert.Equal(clip.Capture.Expected.VideoFrames, report.DecodedVideoFrames);
        Assert.Equal(clip.Capture.Expected.AudioSampleFrames, report.DecodedAudioSampleFrames);
        Assert.True(File.Exists(report.CaptureLog));
        Assert.Equal(Path.Combine(directory.FullName, "八声道-qc2.capture.json"), report.CaptureLog);
        Assert.Equal("earlier clip", await File.ReadAllTextAsync(earlierMedia, Cancellation));
        Assert.Equal("earlier QC", await File.ReadAllTextAsync(earlierLog, Cancellation));
        using var encoding = JsonDocument.Parse(await File.ReadAllBytesAsync(clip.Path + ".encoding.json", Cancellation));
        Assert.Equal("Ffv1", encoding.RootElement.GetProperty("codec").GetString());
        Assert.Equal("pcm", encoding.RootElement.GetProperty("audioCodec").GetString());
        Assert.Equal(report.DecodedVideoFrames, encoding.RootElement.GetProperty("decodedVideoFrames").GetInt64());
        Assert.True(await NextPicture(session) > firstFrame);
        Assert.True(session.AudioLevels!.LeftPeak > 0);

        Assert.Equal(raw.Path, next.Path);
        Assert.Equal(next.Capture.Expected.VideoFrames, next.Capture.AudioPackets);
        Assert.Null(next.Capture.CaptureError);
        Assert.False(File.Exists(next.Path + ".encoding.json"));
        Assert.True(session.CanStartRecording);
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task EncodedQueueOverflowRetainsOnlyItsPrefixAndPreviewCanRecordAgain()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await NextPicture(session);
        var requested = Path.Combine(directory.FullName, "overflow.mkv");
        using var release = new ManualResetEventSlim();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = session.StartRecording(1, () => TestSignalRecording.OpenEncoded(requested, TestSignalScenario.Normal, () =>
        {
            writing.TrySetResult();
            if (!release.Wait(Timeout, Cancellation))
                throw new TimeoutException("The encoder test gate timed out.");
        }));
        try
        {
            await writing.Task.WaitAsync(Timeout, Cancellation);
            var blockedAt = await NextPicture(session);
            PreviewFrame? picture = null;
            await Until(() => session.TryTakeLatest(ref picture) && picture!.SourceTag is long at && at > blockedAt + 4);
            Assert.False(handle.Completion.IsCompleted);
            Assert.True(session.AudioLevels!.LeftPeak > 0);
        }
        finally
        {
            release.Set();
            try { await session.StopRecordingAsync().WaitAsync(Timeout, CancellationToken.None); }
            catch (IOException) { } // The overflow is asserted below, after the worker releases the gate.
        }

        var error = await Assert.ThrowsAsync<IOException>(() => handle.Completion.WaitAsync(Timeout, Cancellation));
        var prefix = requested + ".partial.mkv";
        Assert.Contains("queue filled", error.Message);
        Assert.Contains(prefix, error.Message);
        Assert.True(new FileInfo(prefix).Length > 0);
        Assert.False(File.Exists(requested));
        using var checkpoint = JsonDocument.Parse(await File.ReadAllBytesAsync(prefix + ".checkpoint.json", Cancellation));
        var state = checkpoint.RootElement;
        Assert.Equal(1, state.GetProperty("queueRejectedPackets").GetInt32());
        Assert.Equal(1, state.GetProperty("queueRejectedVideoPackets").GetInt32());
        Assert.Equal(handle.VideoFrames, state.GetProperty("videoFramesToEncoder").GetInt64());
        Assert.InRange(handle.VideoFrames, 1, 2);
        Assert.True(state.GetProperty("completeClusterBytes").GetInt64() > 0);

        var next = session.StartRecording(Path.Combine(directory.FullName, "next.mkv"), RecordingOutput.Ffv1);
        await Until(() => next.VideoFrames >= 3);
        var saved = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        Assert.Null(saved.Capture.CaptureError);
        Assert.True(File.Exists(saved.Path + ".encoding.json"));
        Assert.True(session.CanStartRecording);
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task EncodingReportFailureStillIdentifiesThePublishedMedia()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await NextPicture(session);
        var path = Path.Combine(directory.FullName, "report-failure.mkv");
        var encoded = session.StartRecording(path, RecordingOutput.Ffv1);
        encoded.ContainerAttempted += attempt =>
        {
            if (attempt.Status == NativeContainerStatus.Selected)
                File.WriteAllText(Path.ChangeExtension(path, attempt.Container.ToLowerInvariant()) + ".encoding.json", "earlier report");
        };
        await Until(() => encoded.VideoFrames >= 3);
        var error = await Assert.ThrowsAsync<IOException>(() => session.StopRecordingAsync().WaitAsync(Timeout, Cancellation));
        var saved = Assert.IsType<string>(encoded.PublishedPath);
        Assert.True(File.Exists(saved));
        Assert.Contains(saved, error.Message);
        Assert.Equal("earlier report", await File.ReadAllTextAsync(saved + ".encoding.json", Cancellation));
        Assert.True(File.Exists(path + ".partial.mkv.checkpoint.json"));
        Assert.True(session.CanStartRecording);
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task UnexpectedEncoderExitAllowsANewClipOnTheSameReceiver()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        var before = await NextPicture(session);
        var path = Path.Combine(directory.FullName, "encoder-exit.mkv");
        var destination = TestSignalRecording.OpenEncoded(path, TestSignalScenario.Normal);
        var encoded = session.StartRecording(16, () => destination);
        await Until(() => encoded.VideoFrames >= 3);
        destination.Encoder!.AbortEncoder();
        var error = await Assert.ThrowsAsync<IOException>(() => encoded.Completion.WaitAsync(Timeout, Cancellation));
        Assert.Contains(destination.Staging, error.Message);
        Assert.False(File.Exists(path));
        Assert.True(session.CanStartRecording);
        Assert.True(await NextPicture(session) > before);

        var next = session.StartRecording(Path.Combine(directory.FullName, "after-exit.mov"));
        await Until(() => next.VideoFrames >= 3);
        var clip = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        Assert.Null(clip.Capture.CaptureError);
        Assert.True(File.Exists(clip.Path));
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task LosingAnEncodedStartReleasesItsPartialAndPreservesTheWinningClip()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await NextPicture(session);
        var path = Path.Combine(directory.FullName, "lost.mkv");
        var partial = path + ".partial.mkv";
        using var release = new ManualResetEventSlim();
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var competing = Task.Run(() => session.StartRecording(16, () =>
        {
            var file = TestSignalRecording.OpenEncoded(path, TestSignalScenario.Normal);
            opened.TrySetResult();
            if (!release.Wait(Timeout))
            {
                file.DiscardUnstarted();
                throw new TimeoutException("Opening the competing clip timed out.");
            }
            return file;
        }), Cancellation);
        try
        {
            await opened.Task.WaitAsync(Timeout, Cancellation);
            var winner = session.StartRecording(Path.Combine(directory.FullName, "winner.mov"));
            await Until(() => winner.VideoFrames >= 2);
            // A never-started encoder has no checkpoint. Preserve a file created separately during the race.
            var checkpoint = partial + ".checkpoint.json";
            await File.WriteAllTextAsync(checkpoint, "keep", Cancellation);
            release.Set();
            await Assert.ThrowsAsync<InvalidOperationException>(() => competing.WaitAsync(Timeout, Cancellation));
            Assert.False(File.Exists(partial));
            Assert.Equal("keep", await File.ReadAllTextAsync(checkpoint, Cancellation));
            var saved = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
            Assert.Equal(winner.Path, saved.Path);
            Assert.True(File.Exists(saved.Path));
            Assert.Null(saved.Capture.CaptureError);
        }
        finally
        {
            release.Set();
            try { await competing.WaitAsync(Timeout, CancellationToken.None); }
            catch (InvalidOperationException) { } // Stop accessing the gate before leaving this test.
        }
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task EmptyEncodedSegmentReleasesItsReservedFilename()
    {
        var path = Path.Combine(directory.FullName, "empty.mkv");
        var destination = TestSignalRecording.OpenEncoded(path, TestSignalScenario.Normal);
        var recording = new TestSignalRecording(destination, TestSignalScenario.Normal, TimeSpan.Zero, false, 16);
        await Assert.ThrowsAsync<InvalidOperationException>(() => recording.Complete().WaitAsync(Timeout, Cancellation));
        Assert.Empty(directory.GetFiles());
    }

    private static async Task<long> NextPicture(TestSignalMonitorSession session)
    {
        PreviewFrame? frame = null;
        await Until(() => session.TryTakeLatest(ref frame));
        return Assert.IsType<long>(frame!.SourceTag);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(Timeout);
        while (!condition())
            await Task.Delay(5, timeout.Token);
    }
}
