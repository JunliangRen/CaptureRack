using System.Security.Cryptography;
using System.Buffers.Binary;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.TestSignals;
using CaptureRack.QualityControl;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class TestSignalRecordingTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("capturerack-test-record-");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => directory.Delete(recursive: true);

    [Theory]
    [InlineData(TestSignalScenario.Normal, "normal", 80, "84e3790244304f662ef27556814bbc6d23853347c689589aa21b3c4b58f5a035")]
    [InlineData(TestSignalScenario.TimingFaults, "timing-faults", 79, "bf08e6e7bfcdedb611fc714c469d91278e05c4d6adbb8a98fe667d8faafc6d00")]
    [InlineData(TestSignalScenario.MultiChannel, "multichannel", 80, "ed31dd8850a9751912a87d6e8353a7c393fd1bf6ff053092ef41d7cc17e51c30")]
    public async Task MatchesWindowsRecordingForEightyInputCycles(TestSignalScenario scenario, string name, int frames, string originalHash)
    {
        var source = new TestSignalGenerator(scenario);
        source.Render(0);
        var path = Path.Combine(directory.FullName, name + ".mov");
        var recorder = new TestSignalRecording(TestSignalRecording.Open(path), scenario, source.Elapsed, source.NoInput, 80);
        for (int index = 1; index <= 80; index++)
        {
            source.Render(index);
            recorder.Offer(source);
        }
        var clip = await recorder.Complete().WaitAsync(Timeout, Cancellation);
        Assert.Equal(path, clip.Path);
        Assert.Same(recorder.Completion, recorder.Complete());
        Assert.Null(clip.Capture.CaptureError);
        // Golden MOV produced by the pre-extraction Windows recorder, including its complete sample tables.
        using (var movie = File.OpenRead(clip.Path))
            Assert.Equal(originalHash, Convert.ToHexStringLower(await SHA256.HashDataAsync(movie, Cancellation)));
        Assert.Equal(("CaptureRack test signal", "Built-in", scenario.ToString(),
            scenario == TestSignalScenario.MultiChannel ? "8-channel test tone" : "Stereo test tone", "525i59.94 NTSC"),
            (clip.Capture.Device, clip.Capture.Driver, clip.Capture.VideoSource, clip.Capture.AudioSource, clip.Capture.InputMode));
        var expected = clip.Capture.Expected;
        Assert.Equal((frames, 128128L, source.Channels, 16, 720, 486, "bt", "v210"),
            (expected.VideoFrames, expected.AudioSampleFrames, expected.AudioChannels, expected.AudioBits,
            expected.Width, expected.Height, expected.FieldOrder, expected.VideoTag));
        Assert.Equal(80, clip.Capture.AudioPackets);
        Assert.Equal(frames, recorder.VideoFrames);
        Assert.Equal(128128, recorder.AudioSampleFrames);
        var fault = scenario == TestSignalScenario.TimingFaults;
        Assert.Equal(fault ? 12 : 0, clip.Capture.NoInputFrames);
        Assert.Equal(frames - clip.Capture.NoInputFrames, clip.Capture.ValidVideoFrames);
        Assert.Equal(fault ? 1 : 0, clip.Capture.MissingVideoFrames);
        Assert.Equal(fault ? 1 : 0, clip.Capture.TimestampRegressions);
        Assert.Equal(fault ? 1 : 0, clip.Capture.Timing!.AudioTimestampResets);
        if (fault)
        {
            var interval = Assert.Single(clip.Capture.VideoSignalLosses);
            Assert.Equal(TimeSpan.FromTicks(15_015_000), interval.Elapsed);
            Assert.Equal(TimeSpan.FromTicks(4_004_000), interval.Duration);
            Assert.True(interval.Restored);
            Assert.False(interval.StartedUnlocked);
            Assert.Equal(1, clip.Capture.VideoSignalLossCount);
            Assert.Equal(-4800m, clip.Capture.Timing.FirstAudioIssue!.Offset);
            Assert.Equal(70, clip.Capture.Timing.FirstAudioIssue.PacketNumber);
            Assert.Contains(clip.Capture.RecentEvents, e => e.Elapsed == TimeSpan.FromTicks(10_343_666) &&
                e.Description == "Video timestamp gap · 1 suspected missing frame(s).");
        }
        else
        {
            Assert.Empty(clip.Capture.VideoSignalLosses);
            Assert.Empty(clip.Capture.RecentEvents);
        }

        if (Environment.GetEnvironmentVariable("CAPTURERACK_TEST_SIGNAL_QC") == "1")
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var qc = await clip.RunQcAsync(timeout.Token);
            Assert.True(qc.Status == QcStatus.Passed, qc.Summary);
            Assert.Equal(frames, qc.DecodedVideoFrames);
            Assert.Equal(128128, qc.DecodedAudioSampleFrames);
        }
        if (Environment.GetEnvironmentVariable("CAPTURERACK_VALIDATION_OUTPUT") is { Length: > 0 } folder)
        {
            var evidence = Directory.CreateDirectory(Path.Combine(folder, "test-signal-recording"));
            foreach (var file in directory.GetFiles())
                file.CopyTo(Path.Combine(evidence.FullName, file.Name), overwrite: true);
        }
    }

    [Fact]
    public async Task BackgroundQcCanRemainActiveWhileSecondClipRecordsOnTheSamePreview()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        var initial = await NextPicture(session);
        var first = session.StartRecording(Path.Combine(directory.FullName, "first.mov"));
        await Until(() => first.VideoFrames >= 8);
        var firstClip = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        var beforeQc = await NextPicture(session);
        using var release = new ManualResetEventSlim();
        var inspecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ffmpeg = QcReports.FindTools();
        var qc = firstClip.RunQcAsync(Cancellation, stage =>
        {
            if (stage == QcStage.Inspecting)
            {
                inspecting.TrySetResult();
                if (!release.Wait(Timeout, Cancellation))
                    throw new TimeoutException("QC test gate timed out.");
            }
        });
        try
        {
            if (ffmpeg.FfmpegPath is not null && ffmpeg.FfprobePath is not null)
            {
                await inspecting.Task.WaitAsync(Timeout, Cancellation);
                Assert.False(qc.IsCompleted);
            }
            using var writeSecond = new ManualResetEventSlim();
            var second = session.StartRecording(Path.Combine(directory.FullName, "second.mov"), 16,
                path => new ControlledFile(path, () =>
                {
                    if (!writeSecond.Wait(Timeout, Cancellation))
                        throw new TimeoutException("Second segment write gate timed out.");
                }));
            try
            {
                Assert.Equal(0, second.VideoFrames);
                Assert.Equal(0, second.AudioSampleFrames);
                Assert.True(first.VideoFrames >= 8);
                Assert.False(session.CanStartRecording);
                Assert.Throws<InvalidOperationException>(() => session.StartRecording(Path.Combine(directory.FullName, "overlap.mov")));
            }
            finally { writeSecond.Set(); }
            await Until(() => second.VideoFrames >= 3);
            var secondClip = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
            Assert.Equal(second.Path, secondClip.Path);
            Assert.Equal(second.VideoFrames, secondClip.Capture.Expected.VideoFrames);
            Assert.Equal(second.AudioSampleFrames, secondClip.Capture.Expected.AudioSampleFrames);
            Assert.Equal(second.VideoFrames, secondClip.Capture.AudioPackets);
            Assert.NotSame(firstClip.Capture, secondClip.Capture);
            Assert.True(session.CanStartRecording);
            var after = await NextPicture(session);
            Assert.True(after > beforeQc && beforeQc > initial);
            Assert.True(session.AudioLevels!.LeftPeak > 0);
        }
        finally { release.Set(); }
        var report = await qc.WaitAsync(Timeout, Cancellation);
        Assert.Equal(Path.ChangeExtension(first.Path, ".capture.json"), report.CaptureLog);
        Assert.True(File.Exists(report.CaptureLog));
        Assert.False(File.Exists(Path.Combine(directory.FullName, "second.capture.json")));
    }

    [Fact]
    public async Task BlockedScopePaintDoesNotHoldUpTheRecordingClockOrStopCommand()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal, renderScopes: true);
        await NextPicture(session);
        var clip = session.StartRecording(Path.Combine(directory.FullName, "blocked-display.mov"));
        await Until(() => clip.VideoFrames > 0);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var display = Task.Run(async () =>
        {
            while (!entered.Task.IsCompleted)
            {
                session.VisitScopes(_ =>
                {
                    entered.TrySetResult();
                    if (!release.Wait(Timeout, Cancellation))
                        throw new TimeoutException("Scope display gate timed out.");
                });
                await Task.Delay(1, Cancellation);
            }
        }, Cancellation);
        try
        {
            await entered.Task.WaitAsync(Timeout, Cancellation);
            long at = clip.VideoFrames;
            await Until(() => clip.VideoFrames >= at + 5);
            var saved = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
            Assert.Equal(0, saved.Capture.MissingVideoFrames);
            Assert.False(display.IsCompleted);
            Assert.True(session.CanStartRecording);
        }
        finally { release.Set(); }
        await display.WaitAsync(Timeout, Cancellation);
        await NextPicture(session);
    }

    [Fact]
    public async Task SlowWriterPreservesTheAcceptedPrefixWhilePictureMetersAndSpeakerContinue()
    {
        long playedFrames = 0;
        using var speaker = new SpeakerMonitor(new GatedSpeaker((stream, deviceId, cancellation) =>
        {
            stream.MarkPlaying();
            while (!cancellation.WaitHandle.WaitOne(5))
                while (stream.Take(2048, out var packet, out _, out _))
                    if (packet.AsSpan().ContainsAnyExcept((byte)0))
                        Interlocked.Add(ref playedFrames, packet.Count / 4);
        }))
        { Enabled = true };
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal, speaker, AudioMonitorRoute.Default);
        await NextPicture(session);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recording = session.StartRecording(Path.Combine(directory.FullName, "slow.mov"), 1,
            path => new ControlledFile(path, () =>
            {
                entered.TrySetResult();
                if (!release.Wait(Timeout, Cancellation))
                    throw new TimeoutException("Slow writer test gate timed out.");
            }));
        try
        {
            await entered.Task.WaitAsync(Timeout, Cancellation);
            var blockedAt = await NextPicture(session);
            var audioAt = Interlocked.Read(ref playedFrames);
            var metersAt = session.AudioLevels;
            PreviewFrame? display = null;
            await Until(() => session.TryTakeLatest(ref display) && display!.SourceTag is long index && index > blockedAt + 3);
            // More than the monitor queue could already have contained when the writer stalled.
            await Until(() => Interlocked.Read(ref playedFrames) - audioAt >= 16_000);
            Assert.NotSame(metersAt, session.AudioLevels);
            Assert.True(session.AudioLevels!.LeftPeak > 0);
            Assert.False(recording.Completion.IsCompleted);
        }
        finally { release.Set(); }
        var clip = await recording.Completion.WaitAsync(Timeout, Cancellation);
        Assert.Contains("queue filled", clip.Capture.CaptureError, StringComparison.OrdinalIgnoreCase);
        // A one-packet queue can overflow before the disk worker takes its first packet, or while it writes that packet.
        long saved = clip.Capture.Expected.VideoFrames;
        Assert.InRange(saved, 1, 2);
        Assert.Equal(saved, clip.Capture.AudioPackets);
        Assert.InRange(clip.Capture.Expected.AudioSampleFrames, saved * 1601, saved * 1602);
        Assert.True(new FileInfo(clip.Path).Length > saved * TestSignalGenerator.RowBytes * TestSignalGenerator.Height);
        Assert.True(session.CanStartRecording);
        Assert.False(session.Completion.IsCompleted);
    }

    [Theory]
    [InlineData(TestSignalScenario.Normal)]
    [InlineData(TestSignalScenario.MultiChannel)]
    public async Task MovieWriterKeepsItsOwnThreadAcrossEmptyQueueAndFullBurst(TestSignalScenario scenario)
    {
        var writers = new List<(int Id, bool Pooled)>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var file = TestSignalRecording.Open(Path.Combine(directory.FullName, "writer.mov"), path =>
            new ControlledFile(path, () =>
            {
                writers.Add((Environment.CurrentManagedThreadId, Thread.CurrentThread.IsThreadPoolThread));
                if (writers.Count != 2) return;
                writing.TrySetResult();
                if (!release.Task.Wait(Timeout, Cancellation)) throw new TimeoutException("Disk writer was not released.");
            }));
        var source = new TestSignalGenerator(scenario);
        const int capacity = TestSignalWriter.MovieQueueCapacity;
        var recorder = new TestSignalRecording(file, scenario, TimeSpan.Zero, false, capacity);
        try
        {
            source.Render(1);
            recorder.Offer(source);
            await Until(() => recorder.VideoFrames == 1);
            source.Render(2);
            recorder.Offer(source);
            await writing.Task.WaitAsync(Timeout, Cancellation);
            for (int index = 3; index <= capacity + 2; index++)
            {
                source.Render(index);
                recorder.Offer(source);
            }
            Assert.False(recorder.Completion.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            await recorder.Complete().WaitAsync(Timeout, Cancellation);
        }
        var clip = await recorder.Completion;
        Assert.Null(clip.Capture.CaptureError);
        Assert.Equal(capacity + 2, clip.Capture.Expected.VideoFrames);
        Assert.Equal(capacity + 2, clip.Capture.AudioPackets);
        Assert.Equal(capacity + 2, writers.Count);
        Assert.False(writers[0].Pooled);
        Assert.All(writers, thread => Assert.Equal(writers[0], thread));
    }

    [Fact]
    public async Task ThirdPacketOverflowsWhenOnePacketIsWritingAndOneIsQueued()
    {
        var path = Path.Combine(directory.FullName, "accepted-prefix.mov");
        using var release = new ManualResetEventSlim();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var file = TestSignalRecording.Open(path, staging => new ControlledFile(staging, () =>
        {
            writing.TrySetResult();
            if (!release.Wait(Timeout, Cancellation))
                throw new TimeoutException("First packet write timed out.");
        }));
        var source = new TestSignalGenerator(TestSignalScenario.Normal);
        var recorder = new TestSignalRecording(file, TestSignalScenario.Normal, TimeSpan.Zero, false, 1);
        var reference = new TestSignalRecording(TestSignalRecording.Open(Path.Combine(directory.FullName, "reference.mov")),
            TestSignalScenario.Normal, TimeSpan.Zero, false, 2);
        try
        {
            source.Render(1);
            recorder.Offer(source);
            reference.Offer(source);
            await writing.Task.WaitAsync(Timeout, Cancellation);
            source.Render(2);
            recorder.Offer(source);
            reference.Offer(source);
            source.Render(3);
            recorder.Offer(source);
            source.Render(4);
            recorder.Offer(source);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(recorder.Complete(), reference.Complete()).WaitAsync(Timeout, Cancellation);
        }
        var clip = await recorder.Completion;
        Assert.Contains("queue filled at input frame 3", clip.Capture.CaptureError);
        Assert.Equal(2, clip.Capture.Expected.VideoFrames);
        Assert.Equal(2, clip.Capture.AudioPackets);
        Assert.Equal(3203, clip.Capture.Expected.AudioSampleFrames);
        using var actual = File.OpenRead(clip.Path);
        using var expected = File.OpenRead(reference.Path);
        Assert.Equal(await SHA256.HashDataAsync(expected, Cancellation), await SHA256.HashDataAsync(actual, Cancellation));
    }

    [Fact]
    public async Task WriteFailureIsReportedAndAllowsAnotherClipWithoutReopeningPreview()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await NextPicture(session);
        var path = Path.Combine(directory.FullName, "disk-full.mov");
        var recording = session.StartRecording(path, 4, file => new ControlledFile(file, () => throw new IOException("disk full")));
        var error = await Assert.ThrowsAsync<IOException>(() => recording.Completion.WaitAsync(Timeout, Cancellation));
        Assert.Contains("disk full", error.Message);
        Assert.Equal(Assert.Single(directory.GetFiles("*.partial")).FullName, recording.RetainedPath);
        Assert.Contains(recording.RetainedPath!, error.Message);
        Assert.False(File.Exists(path));
        Assert.True(session.CanStartRecording);
        var next = session.StartRecording(Path.Combine(directory.FullName, "recovery.mov"));
        await Until(() => next.VideoFrames >= 2);
        await session.StopAsync().WaitAsync(Timeout, Cancellation);
        var clip = await next.Completion;
        Assert.Null(clip.Capture.CaptureError);
        Assert.True(File.Exists(clip.Path));
        Assert.False(session.CanStartRecording);
    }

    [Fact]
    public async Task RacingOpenCleansOnlyItsOwnStagingFileAndKeepsTheWinningClip()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await NextPicture(session);
        var firstPath = Path.Combine(directory.FullName, "slow-open.mov");
        using var releaseOpen = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Task.Run(() => session.StartRecording(firstPath, 4, path =>
        {
            entered.TrySetResult();
            if (!releaseOpen.Wait(Timeout, Cancellation))
                throw new TimeoutException("Opening the test destination timed out.");
            return File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }), Cancellation);
        try
        {
            await entered.Task.WaitAsync(Timeout, Cancellation);
            var second = session.StartRecording(Path.Combine(directory.FullName, "winner.mov"));
            await Until(() => second.VideoFrames > 0);
            releaseOpen.Set();
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await first.WaitAsync(Timeout, Cancellation));
            var saved = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
            Assert.Equal(second.Path, saved.Path);
            Assert.Equal(saved.Path, Assert.Single(directory.GetFiles()).FullName);
        }
        finally { releaseOpen.Set(); }
    }

    [Fact]
    public async Task ExistingOrRacingDestinationIsNeverOverwritten()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await NextPicture(session);
        var path = Path.Combine(directory.FullName, "collision.mov");
        byte[] sentinel = [0x23, 0x45];
        var recording = session.StartRecording(path);
        await Until(() => recording.VideoFrames > 0);
        await File.WriteAllBytesAsync(path, sentinel, Cancellation);
        var error = await Assert.ThrowsAsync<IOException>(() => session.StopRecordingAsync().WaitAsync(Timeout, Cancellation));
        var retained = Assert.Single(directory.GetFiles("*.partial"));
        Assert.Equal(retained.FullName, recording.RetainedPath);
        Assert.Contains(retained.FullName, error.Message);
        Assert.True(retained.Length > TestSignalGenerator.RowBytes * TestSignalGenerator.Height);
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(path, Cancellation));
        Assert.Throws<IOException>(() => session.StartRecording(path));
        Assert.Single(directory.GetFiles("*.partial"));
        Assert.True(session.CanStartRecording);
    }

    [Fact]
    public async Task EightChannelsRetainIndependentPcmAndTheirChannelCount()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.MultiChannel);
        await NextPicture(session);
        var handle = session.StartRecording(Path.Combine(directory.FullName, "八声道.mov"));
        await Until(() => handle.VideoFrames >= 5);
        var clip = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        Assert.Equal(8, clip.Capture.Expected.AudioChannels);
        Assert.Equal(8, clip.Capture.ChannelClips!.Count);
        if (Environment.GetEnvironmentVariable("CAPTURERACK_TEST_SIGNAL_QC") == "1")
        {
            var report = await clip.RunQcAsync(Cancellation);
            Assert.True(report.Status == QcStatus.Passed, report.Summary);
            Assert.Equal(clip.Capture.Expected.AudioSampleFrames, report.DecodedAudioSampleFrames);
        }
    }

    [Fact]
    public async Task StoppingWithoutInputRemovesOnlyTheEmptyStagingFile()
    {
        var path = Path.Combine(directory.FullName, "empty.mov");
        var recorder = new TestSignalRecording(TestSignalRecording.Open(path), TestSignalScenario.Normal, TimeSpan.Zero, false, 2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => recorder.Complete().WaitAsync(Timeout, Cancellation));
        Assert.Empty(directory.GetFiles());
    }

    [Fact]
    public async Task SegmentStartingDuringLossDoesNotCountAnEarlierLossAsItsOwn()
    {
        var path = Path.Combine(directory.FullName, "loss.mov");
        var source = new TestSignalGenerator(TestSignalScenario.TimingFaults);
        source.Render(45);
        var recorder = new TestSignalRecording(TestSignalRecording.Open(path), TestSignalScenario.TimingFaults,
            source.Elapsed, source.NoInput, 16);
        for (int i = 46; i <= 58; i++)
        {
            source.Render(i);
            recorder.Offer(source);
        }
        var clip = await recorder.Complete().WaitAsync(Timeout, Cancellation);
        Assert.Equal(0, clip.Capture.VideoSignalLossCount);
        var loss = Assert.Single(clip.Capture.VideoSignalLosses);
        Assert.True(loss.StartedUnlocked && loss.Restored);
        Assert.Equal(TimeSpan.Zero, loss.Elapsed);
        Assert.Equal(TimeSpan.FromTicks(4_004_000), loss.Duration);
    }

    private static async Task<long> NextPicture(TestSignalMonitorSession session)
    {
        PreviewFrame? frame = null;
        await Until(() => session.TryTakeLatest(ref frame));
        return Assert.IsType<long>(frame!.SourceTag);
    }

    [Fact]
    public async Task StalledSpeakerDoesNotHoldUpConsecutiveMoviesMetersOrDeviceSwitch()
    {
        using var release = new ManualResetEventSlim();
        var stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new GatedSpeaker((stream, id, cancellation) =>
        {
            if (id == "busy")
            {
                stalled.TrySetResult();
                // Model a renderer that cannot even respond to cancellation until its OS call returns.
                if (!release.Wait(Timeout, CancellationToken.None)) throw new IOException("Timed out waiting for the test renderer.");
                return;
            }
            if (id != "new") throw new IOException("Unexpected endpoint");
            while (!cancellation.WaitHandle.WaitOne(5))
                if (stream.Take(1600, out var packet, out _, out _) && packet.AsSpan().ContainsAnyExcept((byte)0))
                    recovered.TrySetResult();
        });
        using var speaker = new SpeakerMonitor(backend) { DeviceId = "busy", Enabled = true };
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.MultiChannel, speaker, AudioMonitorRoute.Default);
        try
        {
            await stalled.Task.WaitAsync(Timeout, Cancellation);
            var start = await NextPicture(session);
            var first = session.StartRecording(Path.Combine(directory.FullName, "stalled.mov"));
            Assert.Null(session.AudioSpectrum);
            session.RenderSpectrum = true;
            await Until(() => HasTestTones(session.AudioSpectrum));
            await Until(() => first.VideoFrames >= 12);
            session.RenderSpectrum = false;
            Assert.Null(session.AudioSpectrum);
            var firstClip = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
            AssertOriginalMultichannelAudio(firstClip);

            var second = session.StartRecording(Path.Combine(directory.FullName, "muted.mov"));
            await Until(() => second.VideoFrames >= 3);
            speaker.DeviceId = "new";
            speaker.Volume = 0;
            speaker.Enabled = false;
            session.RenderSpectrum = true;
            await Until(() => HasTestTones(session.AudioSpectrum));
            Assert.True(session.AudioLevels!.LeftPeak > 0.12);
            session.MonitorRoute = AudioMonitorRoute.Pair(3);
            await Until(() => session.AudioLevels?.MonitorRoute == AudioMonitorRoute.Pair(3));
            var silentPair = session.AudioLevels!;
            Assert.Equal(0, silentPair.LeftPeak);
            Assert.True(silentPair.PeakForChannel(0) > 0.12);
            await Until(() => session.AudioSpectrum is { Spectrum: { } bins } levels &&
                bins.All(db => Math.Abs(db - levels.SpectrumFloorDbfs) < 0.01));
            Assert.False(recovered.Task.IsCompleted);

            session.MonitorRoute = AudioMonitorRoute.Default;
            speaker.Volume = 1;
            speaker.Enabled = true;
            release.Set();
            await recovered.Task.WaitAsync(Timeout, Cancellation);
            await Until(() => HasTestTones(session.AudioSpectrum));
            var secondClip = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
            AssertOriginalMultichannelAudio(secondClip);
            Assert.NotEqual(firstClip.Path, secondClip.Path);
            Assert.True(await NextPicture(session) > start);
            Assert.True(session.CanStartRecording);
            var events = session.ReadEvents();
            Assert.Empty(events.Events);
            Assert.Equal(0, events.MissingFrames);
            Assert.Equal(0, events.NoInputFrames);
        }
        finally { release.Set(); }
    }

    private static bool HasTestTones(StereoLevels? levels)
    {
        // Each displayed band is the strongest of four bins in a 2048-point FFT at 48 kHz.
        // The generator's 440 and 660 Hz tones peak in bands 4 and 7 after Hann windowing.
        return levels is { SampleRate: 48000, SampleBits: 32, Spectrum: { Count: 256 } bins } &&
            Math.Abs(levels.SpectrumFloorDbfs + 186.64) < 0.02 &&
            bins[4] is > -22 and < -21 && bins[7] is > -25 and < -23 &&
            bins[4] > bins[3] && bins[4] > bins[5] && bins[7] > bins[6] && bins[7] > bins[8];
    }

    private static void AssertOriginalMultichannelAudio(TestSignalRecordedClip clip)
    {
        Assert.Null(clip.Capture.CaptureError);
        Assert.Equal(0, clip.Capture.MissingVideoFrames);
        Assert.Equal(0, clip.Capture.Timing!.AudioDiscontinuities);
        Assert.Equal(8, clip.Capture.Expected.AudioChannels);
        Assert.Equal(clip.Capture.Expected.VideoFrames, clip.Capture.AudioPackets);
        // Read the start of the first original eight-channel PCM packet following the v210 picture.
        using var movie = File.OpenRead(clip.Path);
        Span<byte> size = stackalloc byte[4];
        movie.ReadExactly(size);
        movie.Position = BinaryPrimitives.ReadUInt32BigEndian(size) + 16 + TestSignalGenerator.RowBytes * TestSignalGenerator.Height;
        Span<byte> pcm = stackalloc byte[256 * 8 * sizeof(short)];
        movie.ReadExactly(pcm);
        int positivePeak = 0;
        for (int i = 0; i < pcm.Length; i += 8 * sizeof(short))
            positivePeak = Math.Max(positivePeak, (int)BinaryPrimitives.ReadInt16LittleEndian(pcm[i..]));
        Assert.InRange(positivePeak, 4094, 4096);
    }

    private sealed class GatedSpeaker(Action<SpeakerPlaybackSession, string, CancellationToken> render) : ISpeakerBackend
    {
        public IReadOnlyList<PlaybackDevice> ListDevices() => [];

        public void Render(SpeakerPlaybackSession session, string deviceId, int sampleRate, CancellationToken cancellation) =>
            render(session, deviceId, cancellation);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(Timeout);
        while (!condition())
            await Task.Delay(5, timeout.Token);
    }

    private sealed class ControlledFile(string path, Action beforeVideo)
        : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length >= TestSignalGenerator.RowBytes * TestSignalGenerator.Height)
                beforeVideo();
            base.Write(buffer);
        }
    }
}
