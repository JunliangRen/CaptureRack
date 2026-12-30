using System.Buffers.Binary;
using System.Security.Cryptography;
using CaptureRack.Monitoring.TestSignals;
using CaptureRack.Audio;
using CaptureRack.App;
using CaptureRack.DeckLink;
using CaptureRack.QualityControl;
using Xunit;

namespace CaptureRack.UT;

public sealed class TestSignalTests
{
    [Theory]
    [InlineData(TestSignalScenario.Normal, CaptureAudioFormat.Pcm16, 1)]
    [InlineData(TestSignalScenario.Normal, CaptureAudioFormat.Pcm32, 1)]
    [InlineData(TestSignalScenario.MultiChannel, CaptureAudioFormat.Pcm16, 1)]
    [InlineData(TestSignalScenario.MultiChannel, CaptureAudioFormat.Pcm32, 1)]
    [InlineData(TestSignalScenario.TimingFaults, CaptureAudioFormat.Pcm16, 20)]
    public async Task StalledMovieAcceptsSixteenMoreTicksWithoutSplittingVideoAndPcm(
        TestSignalScenario scenario, CaptureAudioFormat depth, int first)
    {
        var folder = Directory.CreateTempSubdirectory("capturerack-pairs-");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var source = new TestSignalGenerator(scenario);
            var path = Path.Combine(folder.FullName, "accepted.mov");
            var threads = new List<(int Id, bool Pooled)>();
            using var writer = new MovRecording(path, TestSignal.Mode, TestSignal.PixelFormat, depth,
                audioChannels: (uint)source.Channels, testSignal: true, beforeWrite: () =>
                {
                    threads.Add((Environment.CurrentManagedThreadId, Thread.CurrentThread.IsThreadPoolThread));
                    entered.TrySetResult();
                    if (!release.Task.Wait(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken))
                        throw new TimeoutException("The test did not release the MOV writer.");
                });

            void Emit(int index)
            {
                source.Render(index);
                writer.SubmitTestSignal(source, VideoSignal.Present);
            }

            try
            {
                Emit(first);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                for (var i = 1; i <= 16; i++)
                {
                    Emit(first + i);
                    Assert.Equal(i, writer.PendingPackets);
                }
                Assert.Contains("Storage did not keep up", Assert.Throws<IOException>(() => Emit(first + 17)).Message);
            }
            finally { release.TrySetResult(); }

            var result = writer.Finish();
            Assert.Equal(17, threads.Count);
            Assert.False(Assert.Single(threads.Distinct()).Pooled);
            Assert.Equal(scenario == TestSignalScenario.TimingFaults ? 16 : 17, result.VideoFrames);
            var bytes = File.ReadAllBytes(path);
            var header = bytes.AsSpan().IndexOf("mdat"u8);
            Assert.True(header >= 4);
            var offset = header + 12;
            var samples = 0;
            for (var index = first; index <= first + 16; index++)
            {
                source.Render(index);
                Assert.True(bytes.AsSpan(offset, source.VideoBytes.Length).SequenceEqual(source.VideoBytes));
                offset += source.VideoBytes.Length;
                samples += source.AudioSampleFrames;
                foreach (var sample in source.AudioSamples)
                {
                    if (depth == CaptureAudioFormat.Pcm16)
                        Assert.Equal((short)(sample >> 16), BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset)));
                    else
                        Assert.Equal(sample, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset)));
                    offset += (int)depth / 8;
                }
            }
            Assert.Equal(samples, result.AudioSampleFrames);
            Assert.Equal(offset - header + 4L, BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(header + 4)));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(TestSignalScenario.Normal, 80, 0, 0, 0)]
    [InlineData(TestSignalScenario.TimingFaults, 79, 12, 1, 1)]
    public async Task RecordsExactMediaAndReportsInjectedFaults(TestSignalScenario scenario,
        int videoFrames, int noInputFrames, int missingFrames, int audioResets)
    {
        var folder = Directory.CreateTempSubdirectory("capturerack-test-signal-");
        try
        {
            var path = Path.Combine(folder.FullName, $"{scenario}.mov");
            using var feed = new PreviewFeed();
            var recorder = new PreviewRecorder();
            using var session = new TestSignal.Session(scenario, feed, recorder);
            Assert.False(session.Snapshot().CanStartRecording);

            session.Emit(0);
            feed.FlushFilter();
            PreviewFrame? frame = null;
            Assert.True(feed.TryTakeLatest(ref frame));
            Assert.NotNull(frame);
            Assert.Equal((720, 486), (frame.Width, frame.Height));
            Assert.False(frame.NoInput);
            Assert.NotEqual(frame.Pixels[0], frame.Pixels[120 * 4]);
            Assert.Equal(255, frame.Pixels[3]);
            Assert.NotNull(feed.Scopes);
            Assert.Equal(scenario == TestSignalScenario.TimingFaults ? 1.0 / 60 : 0,
                feed.Scopes.LumaOutsideLegalFraction!.Value, 8);
            Assert.True(session.Snapshot().AudioPeak > 0);
            Assert.True(session.Snapshot().CanStartRecording);
            var started = recorder.Start(path);
            using var delivery = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            delivery.CancelAfter(TimeSpan.FromSeconds(45));
            for (var i = 1; i <= 80; i++)
            {
                // The producer controls synthetic time. Reserve room for the next video/audio pair.
                while (recorder.PendingPackets > 4)
                    await Task.Delay(5, delivery.Token);
                session.Emit(i);
                if (i != 45)
                    continue;
                Assert.True(feed.TryTakeLatest(ref frame));
                Assert.Equal(scenario == TestSignalScenario.TimingFaults, frame!.NoInput);
                if (frame.NoInput)
                    Assert.Equal(new byte[] { 0, 0, 0, 255 }, frame.Pixels[..4]);
            }
            var stats = recorder.Finish();
            var log = CaptureQcLog.Create(stats, started, DateTimeOffset.UtcNow,
                "CaptureRack test signal", "Built-in", scenario.ToString(), "Stereo test tone");

            Assert.Null(log.CaptureError);
            Assert.Equal(videoFrames, log.Expected.VideoFrames);
            Assert.Equal(128128, log.Expected.AudioSampleFrames);
            Assert.Equal((720, 486, "bt", "v210", 16), (log.Expected.Width, log.Expected.Height,
                log.Expected.FieldOrder, log.Expected.VideoTag, log.Expected.AudioBits));
            Assert.Equal(noInputFrames, log.NoInputFrames);
            Assert.Equal(videoFrames - noInputFrames, log.ValidVideoFrames);
            Assert.Equal(80, log.AudioPackets);
            Assert.Equal(missingFrames, log.MissingVideoFrames);
            Assert.Equal(audioResets, log.Timing!.AudioTimestampResets);
            Assert.Equal(0, log.Timing.ApparentAudioGapSamples);
            if (scenario == TestSignalScenario.TimingFaults)
            {
                Assert.Equal(-4800m, log.Timing.FirstAudioIssue!.Offset);
                Assert.Equal(70, log.Timing.FirstAudioIssue.PacketNumber);
                Assert.Contains(stats.Events, item => item.Kind == CaptureEventKind.FrameGap &&
                    item.MissingFrames == 1 && item.Elapsed == TimeSpan.FromTicks(10_343_666));
                var interval = Assert.Single(log.VideoSignalLosses);
                Assert.Equal(1, log.VideoSignalLossCount);
                Assert.Equal(TimeSpan.FromTicks(15_015_000), interval.Elapsed);
                Assert.Equal(TimeSpan.FromTicks(4_004_000), interval.Duration);
                Assert.Equal(interval.Duration, log.VideoSignalLossDuration);
                Assert.True(interval.Restored);
                Assert.False(interval.StartedUnlocked);
                Assert.Contains(stats.Events, item => item.Kind == CaptureEventKind.SignalLost && item.Elapsed == interval.Elapsed);
                Assert.Contains(stats.Events, item => item.Kind == CaptureEventKind.SignalRestored &&
                    item.Elapsed == interval.Elapsed + interval.Duration && item.SignalLossDuration == interval.Duration);
            }
            else
            {
                Assert.Null(log.Timing.FirstAudioIssue);
                Assert.Empty(log.RecentEvents);
                Assert.Empty(log.VideoSignalLosses);
                Assert.Equal(0, log.VideoSignalLossCount);
            }

            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".partial"));
            // Whole-file baselines from the original separate-packet Windows MOV writer.
            await using (var movie = File.OpenRead(path))
                Assert.Equal(scenario == TestSignalScenario.Normal
                    ? "84e3790244304f662ef27556814bbc6d23853347c689589aa21b3c4b58f5a035"
                    : "bf08e6e7bfcdedb611fc714c469d91278e05c4d6adbb8a98fe667d8faafc6d00",
                    Convert.ToHexStringLower(await SHA256.HashDataAsync(movie, delivery.Token)));
            session.Emit(81);
            Assert.True(session.Snapshot().CanStartRecording);

            // The CI integration step supplies FFmpeg. Unit tests also run on machines without it.
            if (Environment.GetEnvironmentVariable("CAPTURERACK_TEST_SIGNAL_QC") == "1")
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                var result = await QcReports.RunAsync(path, log, cancellation: timeout.Token);
                Assert.True(result.Status == QcStatus.Passed, result.Summary);
                Assert.Equal(videoFrames, result.DecodedVideoFrames);
                Assert.Equal(128128, result.DecodedAudioSampleFrames);
                Assert.True(File.Exists(result.CaptureLog));
                Assert.True(File.Exists(result.FrameMd5));
                Assert.True(File.Exists(result.QcToolsReport));
                if (scenario == TestSignalScenario.Normal)
                    Assert.Empty(result.Warnings);
                else
                {
                    Assert.Contains(result.Warnings, warning => warning.Contains("missing frames", StringComparison.OrdinalIgnoreCase));
                    Assert.Contains(result.Warnings, warning => warning.Contains("Video lock lost 1", StringComparison.OrdinalIgnoreCase));
                    using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(result.CaptureLog));
                    var capture = report.RootElement.GetProperty("capture");
                    var intervals = capture.GetProperty("videoSignalLosses");
                    Assert.Equal(1, intervals.GetArrayLength());
                    Assert.Equal("00:00:01.5015000", intervals[0].GetProperty("elapsed").GetString());
                    Assert.Equal("00:00:00.4004000", intervals[0].GetProperty("duration").GetString());
                    Assert.Contains(result.Warnings, warning => warning.Contains("no input", StringComparison.OrdinalIgnoreCase));
                    Assert.Contains(result.Warnings, warning => warning.Contains("audio timestamp", StringComparison.OrdinalIgnoreCase));
                }
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SwitchingUnavailableMonitorOutputPreservesRecording()
    {
        var directory = Directory.CreateTempSubdirectory();
        var original = CaptureRack.Audio.PlaybackDevices.SelectedId;
        try
        {
            CaptureRack.Audio.PlaybackDevices.SelectedId = "missing-endpoint";
            using var monitor = new LocalAudioMonitor { Enabled = true, Volume = 0.001 };
            var recorder = new PreviewRecorder();
            using var source = new TestSignal.Session(TestSignalScenario.Normal, new PreviewFeed(), recorder, monitor);
            source.Emit(0);
            recorder.Start(Path.Combine(directory.FullName, "switch.mov"));
            using var delivery = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            delivery.CancelAfter(TimeSpan.FromSeconds(45));
            for (int frame = 1; frame <= 30; frame++)
            {
                if (frame == 5) CaptureRack.Audio.PlaybackDevices.SelectedId = "";
                if (frame == 23) CaptureRack.Audio.PlaybackDevices.SelectedId = "disconnected-endpoint";
                while (recorder.PendingPackets > 4)
                    await Task.Delay(5, delivery.Token);
                source.Emit(frame);
                await Task.Delay(33, delivery.Token);
            }
            var result = recorder.Finish();
            var log = CaptureQcLog.Create(result, DateTimeOffset.UtcNow.AddSeconds(-1), DateTimeOffset.UtcNow,
                "Test signal", "Built-in", "Normal", "Stereo");
            Assert.Null(log.CaptureError);
            Assert.Equal(30, log.Expected.VideoFrames);
            Assert.Equal(48048, log.Expected.AudioSampleFrames);
        }
        finally
        {
            CaptureRack.Audio.PlaybackDevices.SelectedId = original;
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task LosingActiveSpeakerDuringRecordingPreservesAllMedia()
    {
        var directory = Directory.CreateTempSubdirectory();
        var connected = new TaskCompletionSource<SpeakerPlaybackSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reopening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var delivery = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        delivery.CancelAfter(TimeSpan.FromSeconds(45));
        using var disconnect = new ManualResetEventSlim();
        using var stop = new ManualResetEventSlim();
        using var monitor = new LocalAudioMonitor(new WasapiPlayback(48000, new TestSpeakerBackend((session, _) =>
        {
            if (connected.TrySetResult(session))
            {
                disconnect.Wait(TimeSpan.FromSeconds(10));
                throw new IOException("Simulated endpoint disconnect");
            }
            reopening.TrySetResult();
            stop.Wait(delivery.Token);
        }))) { Enabled = true };
        try
        {
            var endpoint = await connected.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var recorder = new PreviewRecorder();
            using var source = new TestSignal.Session(TestSignalScenario.Normal, new PreviewFeed(), recorder, monitor);
            source.Emit(0);
            var path = Path.Combine(directory.FullName, "disconnect.mov");
            var started = recorder.Start(path);
            source.Emit(1);
            Assert.True(endpoint.Take(64, out var samples, out _, out _));
            Assert.Contains(samples, b => b != 0);
            disconnect.Set();
            await reopening.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            // Keep rendering blocked across more packets than fit in the speaker queue.
            for (int frame = 2; frame <= 15; frame++)
            {
                while (recorder.PendingPackets > 4)
                    await Task.Delay(5, delivery.Token);
                source.Emit(frame);
                await Task.Delay(33, delivery.Token);
            }
            var log = CaptureQcLog.Create(recorder.Finish(), started, DateTimeOffset.UtcNow,
                "Test signal", "Built-in", "Normal", "Stereo");
            Assert.Null(log.CaptureError);
            Assert.Equal(15, log.Expected.VideoFrames);
            Assert.Equal(24024, log.Expected.AudioSampleFrames);
            Assert.True(File.Exists(path));
            if (Environment.GetEnvironmentVariable("CAPTURERACK_TEST_SIGNAL_QC") == "1")
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                var result = await QcReports.RunAsync(path, log, cancellation: timeout.Token);
                Assert.Equal(QcStatus.Passed, result.Status);
                Assert.Equal(15, result.DecodedVideoFrames);
                Assert.Equal(24024, result.DecodedAudioSampleFrames);
                ValidationEvidence.Save("endpoint-loss", new { result.DecodedVideoFrames, result.DecodedAudioSampleFrames, log.Expected });
            }
        }
        finally
        {
            disconnect.Set();
            stop.Set();
            monitor.Enabled = false;
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RealTimePreviewPublishesFramesAndStopsOnCancellation()
    {
        using var feed = new PreviewFeed();
        var recorder = new PreviewRecorder();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(10));
        var stats = await Task.Run(() => TestSignal.Run(TestSignalScenario.Normal, feed, recorder, null, update =>
        {
            Assert.Equal(TestSignal.Mode, update.Mode);
            if (update.Stats.VideoFrames >= 2)
                stop.Cancel();
        }, stop.Token), stop.Token);
        PreviewFrame? frame = null;
        Assert.True(feed.TryTakeLatest(ref frame));
        Assert.True(stats.VideoFrames >= 2);
        Assert.Throws<InvalidOperationException>(() => recorder.Start("unused.mov"));
    }
}
