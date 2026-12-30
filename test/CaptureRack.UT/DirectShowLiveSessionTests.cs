using System.Text.Json;
using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.DirectShow.Windows.Capture;
using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.UT;

public sealed class DirectShowLiveSessionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(true, false, true, false, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, true, false, true, true)]
    [InlineData(true, true, true, true, true)]
    [InlineData(true, true, true, true, false)]
    public void ManualReportKeepsLegacyFieldsAndOnlyAddsDeliveredPackets(bool sample, bool selectAudio,
        bool receivedVideo, bool receivedAudio, bool aligned)
    {
        var device = new DirectShowDevice(0, "fixture", "Camera");
        var video = new DirectShowFormat(1, "pin", "Video", "video", Guid.Empty, Guid.Empty, Guid.Empty);
        var pcm = new DirectShowFormat(2, "mic", "Audio", "audio", Guid.Empty, Guid.Empty, Guid.Empty)
        { SampleRate = 48000, Channels = 2, BitsPerSample = 24, BlockAlign = 8, WaveFormatTag = 1 };
        var videoCount = new CapturePacketCounter();
        var audioCount = new CapturePacketCounter();
        if (receivedVideo) videoCount.Receive(new([], true), 13);
        if (receivedAudio) audioCount.Receive(new(new byte[aligned ? 16 : 15], true, TimeSpan.Zero, TimeSpan.FromTicks(72)));
        var vs = DirectShowStreamStats.From(videoCount.Snapshot());
        var aus = selectAudio ? DirectShowStreamStats.From(audioCount.Snapshot()) : null;
        var result = new DirectShowCaptureResult(device, video, selectAudio ? pcm : null, vs, aus, null, sample ? "duration" : "negotiated", null);
        var reason = new DirectShowDiagnosticFailure("receive", null, "redacted");
        var check = new DirectShowDiagnosticCheck(video, result.AudioFormat, result, null) { FirstVideoPacket = vs.First, FirstAudioPacket = aus?.First };
        var report = JsonSerializer.SerializeToElement(check.ToReport(reason));
        var previous = JsonSerializer.SerializeToElement(new
        {
            NegotiatedVideo = video,
            NegotiatedAudio = result.AudioFormat,
            result.StopReason,
            VideoSamples = sample ? vs : null,
            AudioSamples = sample ? aus : null,
            result.DriverDroppedFrames,
            Failure = reason
        });
        foreach (var property in previous.EnumerateObject())
            Assert.True(JsonElement.DeepEquals(property.Value, report.GetProperty(property.Name)), property.Name);
        Assert.Equal(7 + (receivedVideo ? 1 : 0) + (receivedAudio ? 1 : 0), report.EnumerateObject().Count());
        Assert.Equal(receivedVideo, report.TryGetProperty("FirstVideoPacket", out var first));
        if (receivedVideo) Assert.Equal(vs.First, first.Deserialize<CapturePacketInfo>());
        Assert.Equal(receivedAudio, report.TryGetProperty("FirstAudioPacket", out first));
        if (receivedAudio)
        {
            var expected = new CaptureRack.Camera.CameraPcmSampleEvidence(aligned ? 16 : 15, aligned ? 2 : null,
                TimeSpan.Zero, TimeSpan.FromTicks(72), true);
            Assert.Equal(expected, first.Deserialize<CaptureRack.Camera.CameraPcmSampleEvidence>());
        }
    }

    [Fact]
    public void SampleWorkerTransportsFirstPacketDetailsWithoutChangingExistingStreamReport()
    {
        var counter = new CapturePacketCounter();
        counter.Receive(new(new byte[16], true, TimeSpan.Zero, TimeSpan.FromTicks(12)));
        var stats = DirectShowStreamStats.From(counter.Snapshot());
        var json = JsonSerializer.SerializeToElement(stats);
        Assert.Equal(10, json.EnumerateObject().Count());
        Assert.Equal(16, json.GetProperty("Bytes").GetInt64());
        Assert.Equal(1, json.GetProperty("TimestampedSamples").GetInt64());
        Assert.False(json.TryGetProperty("First", out _));
        var packet = new CapturePacketInfo(16, TimeSpan.Zero, TimeSpan.FromTicks(12), true);
        var check = new DirectShowDiagnosticCheck(null, null, null, null) { FirstAudioPacket = stats.First };
        var copy = JsonSerializer.SerializeToElement(check).Deserialize<DirectShowDiagnosticCheck>();
        Assert.Equal(packet, copy!.FirstAudioPacket);
        Assert.Null(copy.FirstVideoPacket);
    }

    [Fact]
    public async Task TwoClipsShareOneReceiverAndEachReportIsPublishedBeforeStopCompletes()
    {
        var token = TestContext.Current.CancellationToken;
        using var graph = new GraphFixture();
        using var feed = new PreviewFeed();
        var folder = Directory.CreateTempSubdirectory();
        var session = graph.Session;
        DirectShowCaptureResult? ended = null;
        var source = session.RunPreviewAsync(graph.Request, feed, () => Assert.True(session.IsCapturing),
            (_, report, failure) => { Assert.Null(failure); ended = report; });
        try
        {
            await graph.Ready.Task.WaitAsync(Timeout, token);
            Assert.False(session.CanRecord);
            Assert.Null(session.RejectedPackets);
            graph.SendFrame();
            await graph.WaitDecoded(1, token);
            Assert.True(session.CanRecord);
            await session.RunPreviewAsync(graph.Request, feed, () => Assert.Fail(), (_, _, _) => Assert.Fail());
            for (int count = 2; count <= 3; count++)
            {
                CameraClipResult? result = null;
                var path = Path.Combine(folder.FullName, $"clip-{count}.mkv");
                var clip = session.RecordAsync(path, default, "fixture", new(), null,
                    () => Assert.NotNull(session.Recording), value => result = value);
                Assert.False(clip.IsCompleted);
                Assert.Equal(0, session.RejectedPackets);
                await Assert.ThrowsAsync<InvalidOperationException>(() => session.RecordAsync(path, default, null,
                    new(), null, () => Assert.Fail(), _ => Assert.Fail()));
                for (int i = 0; i < count; i++) graph.SendFrame();
                var first = session.StopRecordingAsync();
                await Task.WhenAll(first, session.StopRecordingAsync()).WaitAsync(Timeout, token);
                Assert.NotNull(result);
                Assert.Null(result.Error);
                Assert.Equal(path, result.PublishedPath);
                Assert.Equal(NativeCaptureReport.PathFor(path), result.ReportPath);
                using var report = JsonDocument.Parse(await File.ReadAllTextAsync(Assert.IsType<string>(result.ReportPath), token));
                Assert.Equal(count, report.RootElement.GetProperty("expectedVideoFrames").GetInt64());
                Assert.Equal(count, report.RootElement.GetProperty("pcmSampleFrames").GetInt64());
                await clip;
                Assert.Null(session.Recording);
                Assert.False(session.IsFinalizing);
                Assert.True(session.CanRecord);
                var previous = session.Preview!.Decoded;
                graph.SendFrame();
                await graph.WaitDecoded(previous + 1, token);
            }
        }
        finally
        {
            await session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None);
            folder.Delete(true);
        }
        await source.WaitAsync(Timeout, token);
        Assert.Equal("cancelled", ended?.StopReason);
        Assert.Equal(1, graph.Opens);
        Assert.True(session.Closing);
        Assert.False(session.IsCapturing);
        await session.RunPreviewAsync(graph.Request, feed, () => Assert.Fail(), (_, _, _) => Assert.Fail());
    }

    [Fact]
    public async Task RecordingStartNotificationFailureDrainsWriterAndAllowsNextClip()
    {
        var token = TestContext.Current.CancellationToken;
        using var graph = new GraphFixture();
        using var feed = new PreviewFeed();
        var folder = Directory.CreateTempSubdirectory();
        var session = graph.Session;
        var source = session.RunPreviewAsync(graph.Request, feed, () => { }, (_, _, _) => { });
        try
        {
            await graph.Ready.Task.WaitAsync(Timeout, token);
            graph.SendFrame();
            await graph.WaitDecoded(1, token);
            var notificationError = new InvalidOperationException("Start notification failed.");
            DirectShowRecording? writer = null;
            CameraClipResult? failed = null;
            await session.RecordAsync(Path.Combine(folder.FullName, "first.mkv"), default, null, new(), null,
                () =>
                {
                    writer = session.Recording;
                    graph.SendFrame();
                    graph.Audio!(new(new byte[5], false));
                    throw notificationError;
                },
                result =>
                {
                    Assert.NotNull(writer);
                    Assert.True(writer.Completion.IsCompleted);
                    Assert.Null(session.Recording);
                    failed = result;
                }).WaitAsync(Timeout, token);
            Assert.NotNull(failed);
            Assert.Same(notificationError, failed.Error);
            Assert.Null(failed.PublishedPath);
            Assert.True(File.Exists(failed.PartialPath));
            Assert.True(File.Exists(failed.ReportPath));
            Assert.NotNull(writer);
            await Assert.ThrowsAsync<IOException>(() => writer.Completion);
            Assert.Equal(1, session.RejectedPackets);
            Assert.True(session.CanRecord);
            var before = session.Preview!.Decoded;
            graph.SendFrame();
            await graph.WaitDecoded(before + 1, token);

            var nextPath = Path.Combine(folder.FullName, "next.mkv");
            CameraClipResult? next = null;
            var clip = session.RecordAsync(nextPath, default, null, new(), null, () => { }, result => next = result);
            graph.SendFrame();
            graph.SendFrame();
            await Task.WhenAll(clip, session.StopRecordingAsync()).WaitAsync(Timeout, token);
            Assert.NotNull(next);
            Assert.Null(next.Error);
            Assert.Equal(nextPath, next.PublishedPath);
            Assert.Equal(NativeCaptureReport.PathFor(nextPath), next.ReportPath);
            using var report = JsonDocument.Parse(await File.ReadAllTextAsync(Assert.IsType<string>(next.ReportPath), token));
            Assert.Equal(2, report.RootElement.GetProperty("expectedVideoFrames").GetInt64());
            Assert.Equal(2, report.RootElement.GetProperty("pcmSampleFrames").GetInt64());
            Assert.Equal(0, report.RootElement.GetProperty("writerRejectedPackets").GetInt64());
            Assert.Equal(1, graph.Opens);
        }
        finally
        {
            await session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None);
            folder.Delete(true);
        }
        await source.WaitAsync(Timeout, token);
    }

    [Fact]
    [Trait("Category", "FFmpegIntegration")]
    public async Task ReportCollisionPublishesTheEncodedCameraClipAndTheNextClipHasItsOwnReport()
    {
        var tools = QcReports.FindTools();
        Assert.SkipWhen(tools is not (not null, not null), "Requires FFmpeg and FFprobe.");
        var token = TestContext.Current.CancellationToken;
        using var graph = new GraphFixture(negotiatedAudio: false, width: 160, height: 120);
        using var feed = new PreviewFeed();
        var folder = Directory.CreateTempSubdirectory();
        var session = graph.Session;
        var source = session.RunPreviewAsync(graph.Request, feed, () => { }, (_, _, _) => { });
        try
        {
            await graph.Ready.Task.WaitAsync(Timeout, token);
            graph.SendFrame();
            await graph.WaitDecoded(1, token);
            for (var i = 0; i < 2; i++)
            {
                var target = Path.Combine(folder.FullName, $"clip-{i}.mkv");
                var results = new List<CameraClipResult>();
                string? selected = null;
                var collision = i == 0;
                var clip = session.RecordAsync(target, tools, "fixture", new(RecordingOutput.Ffv1), attempt =>
                {
                    if (attempt.Status != NativeContainerStatus.Selected) return;
                    selected = Path.ChangeExtension(target, attempt.Container.ToLowerInvariant());
                    if (collision) File.WriteAllText(selected + ".encoding.json", "prior");
                }, () => Assert.NotNull(session.Recording), results.Add);
                for (int frame = 0; frame < 5; frame++) graph.SendFrame();
                await Task.WhenAll(clip, session.StopRecordingAsync()).WaitAsync(Timeout, token);
                var result = Assert.Single(results);
                Assert.Null(result.Error);
                Assert.NotNull(selected);
                Assert.Equal(selected, result.PublishedPath);
                Assert.True(File.Exists(selected));
                Assert.Null(result.PartialPath);
                if (collision)
                {
                    Assert.NotNull(result.ReportError);
                    Assert.Null(result.ReportPath);
                    Assert.Equal("prior", await File.ReadAllTextAsync(selected + ".encoding.json", token));
                    Assert.True(File.Exists(target + ".partial.mkv.checkpoint.json"));
                }
                else
                {
                    Assert.Null(result.ReportError);
                    Assert.Equal(selected + ".encoding.json", result.ReportPath);
                    Assert.True(File.Exists(result.ReportPath));
                }
                Assert.True(session.CanRecord);
                var previous = session.Preview!.Decoded;
                graph.SendFrame();
                await graph.WaitDecoded(previous + 1, token);
            }
            Assert.Equal(1, graph.Opens);
        }
        finally
        {
            await session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None);
            folder.Delete(true);
        }
        await source;
    }

    [Fact]
    public async Task WriterRejectionRetainsPartialAndPreviewCanContinue()
    {
        var token = TestContext.Current.CancellationToken;
        using var graph = new GraphFixture();
        using var feed = new PreviewFeed();
        var folder = Directory.CreateTempSubdirectory();
        var source = graph.Session.RunPreviewAsync(graph.Request, feed, () => { }, (_, _, _) => { });
        try
        {
            await graph.Ready.Task.WaitAsync(Timeout, token);
            graph.SendFrame();
            CameraClipResult? result = null;
            var path = Path.Combine(folder.FullName, "failure.mkv");
            var clip = graph.Session.RecordAsync(path, default, null, new(), null, () => { }, value => result = value);
            graph.SendFrame();
            graph.Audio!(new(new byte[5], false));
            await clip.WaitAsync(Timeout, token);
            Assert.NotNull(result);
            Assert.IsType<IOException>(result.Error);
            Assert.Null(result.PublishedPath);
            Assert.Equal(path + ".partial", result.PartialPath);
            Assert.True(File.Exists(result.ReportPath));
            Assert.Equal(1, graph.Session.RejectedPackets);
            Assert.True(graph.Session.CanRecord);
            long before = graph.Session.Preview!.Decoded;
            graph.SendFrame();
            await graph.WaitDecoded(before + 1, token);
        }
        finally
        {
            await graph.Session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None);
            folder.Delete(true);
        }
        await source;
    }

    [Fact]
    public async Task CloseDrainsActiveClipAndGraphAndPreventsRestart()
    {
        var token = TestContext.Current.CancellationToken;
        using var graph = new GraphFixture();
        using var feed = new PreviewFeed();
        var session = graph.Session;
        var folder = Directory.CreateTempSubdirectory();
        var source = session.RunPreviewAsync(graph.Request, feed, () => { }, (_, _, _) => { });
        try
        {
            await graph.Ready.Task.WaitAsync(Timeout, token);
            graph.SendFrame();
            CameraClipResult? result = null;
            var clip = session.RecordAsync(Path.Combine(folder.FullName, "close.mkv"), default, null,
                new(), null, () => { }, value => result = value);
            graph.SendFrame();
            await session.StopForCloseAsync().WaitAsync(Timeout, token);
            Assert.False(session.IsCapturing);
            Assert.Null(session.Recording);
            Assert.NotNull(result);
            Assert.Null(result.Error);
            Assert.True(File.Exists(result.ReportPath));
            await Task.WhenAll(clip, source);
        }
        finally
        {
            await session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None);
            folder.Delete(true);
        }
    }

    [Fact]
    public async Task ClosePublishesTheLastClipWhileEarlierFileChecksAreWaiting()
    {
        var token = TestContext.Current.CancellationToken;
        using var graph = new GraphFixture();
        using var feed = new PreviewFeed();
        var folder = Directory.CreateTempSubdirectory();
        var session = graph.Session;
        var queue = new RecordedClipQcQueue();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new List<string>();
        var counts = new List<long>();
        var source = session.RunPreviewAsync(graph.Request, feed, () => { }, (_, _, _) => { });
        try
        {
            await graph.Ready.Task.WaitAsync(Timeout, token);
            graph.SendFrame();
            await graph.WaitDecoded(1, token);
            for (int index = 0; index < 3; index++)
            {
                string path = Path.Combine(folder.FullName, $"clip-{index}.mkv");
                var recording = session.RecordAsync(path, default, null, new(), null, () => { }, clip =>
                {
                    Assert.Null(clip.Error);
                    Assert.Equal(path, clip.PublishedPath);
                    published.Add(path);
                    _ = queue.Enqueue(path, async () =>
                    {
                        await release.Task;
                        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(clip.ReportPath!, token));
                        counts.Add(json.RootElement.GetProperty("expectedVideoFrames").GetInt64());
                    });
                });
                for (int frame = 0; frame <= index; frame++) graph.SendFrame();
                var stop = index == 2 ? session.StopForCloseAsync() : session.StopRecordingAsync();
                await Task.WhenAll(recording, stop).WaitAsync(Timeout, token);
                Assert.Equal(index + 1, queue.Count);
                Assert.Equal(index + 1, published.Count);
                Assert.Empty(counts);
            }
            release.SetResult();
            await queue.Completion.WaitAsync(Timeout, token);
            Assert.Equal(new long[] { 1, 2, 3 }, counts);
            Assert.Equal(3, published.Distinct().Count());
            Assert.Equal(1, graph.Opens);
        }
        finally
        {
            release.TrySetResult();
            await session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None);
            await Task.WhenAll(source, queue.Completion).WaitAsync(Timeout, CancellationToken.None);
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GraphFailureRetainsDiagnosticStageAndAllowsAnotherPreview(bool throwFailure)
    {
        using var feed = new PreviewFeed();
        using var graph = new GraphFixture();
        var session = graph.Session;
        graph.ThrowFailure = throwFailure;
        graph.EndWithError.Set();
        for (int i = 0; i < 2; i++)
        {
            bool ended = false;
            await session.RunPreviewAsync(graph.Request, feed, () => { }, (active, report, error) =>
            {
                Assert.False(session.IsCapturing);
                Assert.Equal("Receive samples.", active.DiagnosticStage);
                if (throwFailure)
                    Assert.Equal("graph failed", Assert.IsType<IOException>(error).Message);
                else
                    Assert.Equal("graph failed", report?.Error);
                ended = true;
            }).WaitAsync(Timeout, TestContext.Current.CancellationToken);
            Assert.True(ended);
            Assert.Null(session.Preview);
            Assert.False(session.CanRecord);
        }
        Assert.Equal(2, graph.Opens);
    }

    [Theory]
    [InlineData("io")]
    [InlineData("invalid-data")]
    [InlineData("argument")]
    [InlineData("com")]
    public async Task MjpegDecodeFaultDoesNotStopGraphAndNextPacketProducesTheExpectedBgraFrame(string fault)
    {
        var token = TestContext.Current.CancellationToken;
        var invocations = 0;
        var decoded = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        using var graph = new GraphFixture(jpeg: true, negotiatedAudio: false, (raw, width, height) =>
        {
            Assert.Equal((4, 2), (width, height));
            Assert.Equal(16, raw.Length);
            if (Interlocked.Increment(ref invocations) == 1)
                return fault switch
                {
                    "io" => throw new IOException("unreadable jpeg"),
                    "invalid-data" => throw new InvalidDataException("Unreadable MJPEG frame."),
                    "argument" => throw new ArgumentException("bad frame"),
                    "com" => Task.FromException<byte[]>(new System.Runtime.InteropServices.COMException("bad jpeg")),
                    _ => throw new InvalidOperationException()
                };
            return Task.FromResult(decoded);
        });
        using var feed = new PreviewFeed();
        var source = graph.Session.RunPreviewAsync(graph.Request, feed, () => { }, (_, _, _) => { });
        try
        {
            await graph.Ready.Task.WaitAsync(Timeout, token);
            Assert.NotNull(graph.Request.ExpectedAudio);
            var active = Assert.IsType<DirectShowPreviewSession>(graph.Session.Preview);
            Assert.Null(active.NegotiatedAudio);
            graph.SendFrame();
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(Timeout);
            while (active.Unreadable == 0) await Task.Delay(5, wait.Token);
            Assert.Equal(0, active.Decoded);
            Assert.Null(active.ReadAudioLevels());
            Assert.True(graph.Session.CanRecord);
            graph.SendFrame();
            await graph.WaitDecoded(1, token);
            PreviewFrame? frame = null;
            Assert.True(feed.TryTakeLatest(ref frame));
            Assert.NotNull(frame);
            Assert.Equal("MJPG", frame.SignalFormat);
            Assert.Equal(decoded, frame.Pixels.AsSpan(0, decoded.Length).ToArray());
            Assert.Equal(2, active.Received);
            Assert.Equal(1, active.Unreadable);
            Assert.Equal(0, active.SkippedBeforeDecode);
        }
        finally { await graph.Session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None); }
        await source;
    }

    private sealed class GraphFixture : IDisposable
    {
        private readonly DirectShowFormat videoFormat;
        private readonly bool negotiatedAudio;
        private readonly DirectShowFormat audioFormat = DirectShowRecordingTests.Audio();
        private CaptureSampleHandler? video;
        internal CaptureSampleHandler? Audio { get; private set; }
        internal DirectShowLiveSession Session { get; }
        internal DirectShowCaptureRequest Request => new("fixture", videoFormat.Index, audioFormat.Index, TimeSpan.Zero)
        { ExpectedVideo = videoFormat, ExpectedAudio = audioFormat };
        internal TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ManualResetEvent EndWithError { get; } = new(false);
        internal int Opens { get; private set; }
        internal bool ThrowFailure { get; set; }

        internal GraphFixture(bool jpeg = false, bool negotiatedAudio = true,
            Func<DirectShowSampleSession.RawFrame, int, int, Task<byte[]>>? decode = null, int width = 4, int height = 2)
        {
            videoFormat = DirectShowRecordingTests.Video(width, height);
            if (jpeg) videoFormat = videoFormat with { FourCc = "MJPG" };
            this.negotiatedAudio = negotiatedAudio;
            Session = new(decode ?? ((_, _, _) => throw new InvalidOperationException("Unexpected JPEG")), Run);
        }

        private DirectShowCaptureResult Run(DirectShowCaptureRequest request, Action<DirectShowFormat, DirectShowFormat?> formats,
            CaptureSampleHandler acceptVideo, CaptureSampleHandler acceptAudio, CancellationToken stop,
            Action<Func<DirectShowControlChange?, DirectShowControl[]>> controls, Action<string> stage)
        {
            Opens++;
            formats(videoFormat, negotiatedAudio ? audioFormat : null);
            video = acceptVideo;
            Audio = acceptAudio;
            stage("Receive samples.");
            Ready.TrySetResult();
            int index = WaitHandle.WaitAny([stop.WaitHandle, EndWithError], TimeSpan.FromSeconds(30));
            if (index == WaitHandle.WaitTimeout) throw new TimeoutException("Graph fixture did not stop.");
            if (ThrowFailure) throw new IOException("graph failed");
            var stats = new DirectShowStreamStats(0, 0, 0, 0, 0, null, null, null, null, null);
            return new(new(0, request.Device, "fixture"), videoFormat, negotiatedAudio ? audioFormat : null, stats, negotiatedAudio ? stats : null, null,
                index == 0 ? "cancelled" : "error", index == 0 ? null : "graph failed");
        }

        internal void SendFrame()
        {
            video!(new(new byte[videoFormat.Width!.Value * videoFormat.Height!.Value * 2], false));
            if (negotiatedAudio) Audio!(new(new byte[6], false));
        }

        internal async Task WaitDecoded(long count, CancellationToken token)
        {
            using var delay = CancellationTokenSource.CreateLinkedTokenSource(token);
            delay.CancelAfter(Timeout);
            while (Session.Preview!.Decoded < count) await Task.Delay(5, delay.Token);
        }

        public void Dispose() => EndWithError.Dispose();
    }
}
