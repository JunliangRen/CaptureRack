using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class TestSignalMonitorSessionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData(TestSignalScenario.Normal, 2)]
    [InlineData(TestSignalScenario.MultiChannel, 8)]
    public async Task PublishesNativeRasterAndMeasuresTheGeneratedPcm(TestSignalScenario scenario, int channels)
    {
        await using var session = TestSignalMonitorSession.Start(scenario);
        var picture = await WaitForFrameAsync(session);
        Assert.Equal((720, 486, 720 * 4), (picture.Width, picture.Height, picture.Stride));
        Assert.Equal(PreviewScanMode.BottomFirst, picture.SignalScanMode);
        Assert.Equal(CapturePixelFormat.V210, picture.Format);
        Assert.Equal(4d / 3, picture.DisplayAspectRatio);
        Assert.False(picture.NoInput);
        Assert.NotEqual(picture.Pixels[0], picture.Pixels[120 * 4]);
        Assert.Equal(255, picture.Pixels[3]);

        var levels = Assert.IsType<Audio.StereoLevels>(session.AudioLevels);
        Assert.Equal(channels, levels.ChannelCount);
        Assert.Equal(48000u, levels.SampleRate);
        Assert.Equal(32u, levels.SampleBits);
        Assert.InRange(levels.LeftPeak, .124, .126);
        Assert.InRange(levels.RightPeak, .088, .090);
        Assert.Equal(0, levels.TotalClips);
        var following = await WaitForFrameAsync(session);
        Assert.True(Assert.IsType<long>(following.SourceTag) > Assert.IsType<long>(picture.SourceTag));
    }

    [Fact]
    public async Task SlowDisplayKeepsItsPixelsAndResumesAtTheNewestPicture()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        var held = await WaitForFrameAsync(session);
        var inputIndex = Assert.IsType<long>(held.SourceTag);
        byte[] original = [.. held.Pixels];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(Timeout);
        var levels = session.AudioLevels;
        // Let four more input packets pass without allowing the display to exchange its picture.
        for (var i = 0; i < 4; i++)
        {
            var previous = levels;
            while (ReferenceEquals(previous, levels))
            {
                await Task.Delay(5, limit.Token);
                levels = session.AudioLevels;
            }
        }

        var newest = await WaitForFrameAsync(session);
        Assert.True(Assert.IsType<long>(newest.SourceTag) >= inputIndex + 2);
        Assert.Equal(inputIndex, held.SourceTag);
        Assert.True(original.AsSpan().SequenceEqual(held.Pixels));
    }

    [Fact]
    public async Task LayoutSwitchesShareTheRunAndRegenerateTheRequestedScopeRaster()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        var first = await WaitForFrameAsync(session);
        session.VisitScopes(_ => Assert.Fail("Focus layout should not publish scopes."));
        session.SetScopeDisplaySize(256, 128, 64, 1);
        session.RenderScopes = true;
        var small = await WaitForScopesAsync(session, 256, 128);
        Assert.Equal((10, 10), (small.LumaScaleBits, small.InputBits));
        Assert.Equal(VideoScopeWaveformMode.Luma, small.WaveformMode);
        Assert.Equal(256 * 128 * 4, small.LumaWaveform.Length);
        // The first color bar has luma 720/1023, which plots at row 38 of this raster.
        Assert.InRange(small.LumaWaveform[(38 * 256 + 10) * 4 + 1], (byte)200, byte.MaxValue);

        session.RenderScopes = false;
        session.VisitScopes(_ => Assert.Fail("The hidden scope must not present a stale buffer."));
        var next = await WaitForFrameAsync(session);
        Assert.True(Assert.IsType<long>(next.SourceTag) > Assert.IsType<long>(first.SourceTag));
        session.SetScopeDisplaySize(new VideoScopeDisplaySize(192, 80, 48, 2));
        session.RenderScopes = true;
        var large = await WaitForScopesAsync(session, 384, 160);
        Assert.Equal(384 * 160 * 4, large.LumaWaveform.Length);
        Assert.Equal(97 * 97 * 4, large.Vectorscope.Length);
    }

    [Fact]
    public async Task ChangingBothScopeSelectorsPreservesChromaTargetsAndTheRunningReceiver()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        var first = await WaitForFrameAsync(session);
        session.SetScopeDisplaySize(256, 128, 128, 1);
        session.RenderScopes = true;
        var luma = await WaitForScopesAsync(session, 256, 128);
        Assert.Equal(129, luma.Raster.VectorSize);
        // Native v210 bars: neutral (Cb,Cr)=(512,512), yellow=(176,568), blue=(848,456).
        foreach (var (x, y) in new[] { (64, 64), (22, 57), (106, 71) })
            Assert.InRange(luma.Vectorscope[(y * 129 + x) * 4 + 1], (byte)200, byte.MaxValue);

        foreach (var (mode, ire) in new[]
        {
            (VideoScopeWaveformMode.Luma, true), (VideoScopeWaveformMode.RgbParade, true),
            (VideoScopeWaveformMode.RgbParade, false), (VideoScopeWaveformMode.Luma, false)
        })
        {
            session.SetScopeDisplayMode(mode, ire);
            var updated = await WaitForScopesAsync(session, 256, 128, s => s.WaveformMode == mode && s.IreScale == ire);
            Assert.Equal(luma.Vectorscope, updated.Vectorscope);
            if (mode == VideoScopeWaveformMode.RgbParade)
            {
                // First bar has equal R/G/B at approximately 191, in three independent columns.
                Assert.True(updated.LumaWaveform[(32 * 256 + 5) * 4 + 2] > 200);
                Assert.True(updated.LumaWaveform[(32 * 256 + 90) * 4 + 1] > 200);
                Assert.True(updated.LumaWaveform[(32 * 256 + 175) * 4] > 200);
            }
        }
        var last = await WaitForFrameAsync(session);
        Assert.True(Assert.IsType<long>(last.SourceTag) > Assert.IsType<long>(first.SourceTag));
    }

    [Fact]
    public async Task LosingAndRegainingSignalPublishesBlackAndSilenceThenRestoresThem()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.TimingFaults, renderScopes: true);
        await WaitForFrameAsync(session, frame => !frame.NoInput);
        var lost = await WaitForFrameAsync(session, frame => frame.NoInput && session.AudioLevels is { LeftPeak: 0, RightPeak: 0 });
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, lost.Pixels[..4]);
        Assert.InRange(Assert.IsType<long>(lost.SourceTag) % 120, 45, 56);
        var recovered = await WaitForFrameAsync(session, frame => !frame.NoInput && session.AudioLevels is { LeftPeak: > 0, RightPeak: > 0 });
        Assert.True(Assert.IsType<long>(recovered.SourceTag) > Assert.IsType<long>(lost.SourceTag));
        Assert.NotEqual(recovered.Pixels[0], recovered.Pixels[120 * 4]);
    }

    [Fact]
    public void FirstSpectrumAfterRoutingToSilentChannelsRetainsOnlyTheNewPair()
    {
        var monitor = new StereoMonitor(CaptureAudioFormat.Pcm32, channels: 8);
        int[] packetFrame = [int.MaxValue, int.MaxValue, 0, 0, 0, 0, 0, 0];
        for (int i = 0; i < 2048; i++)
            monitor.AddFrame(packetFrame);
        Assert.True(monitor.Read()!.Analyze().Spectrum!.Max() > -1);

        monitor.SwitchSpectrumRoute(AudioMonitorRoute.Pair(3));
        // A single NTSC PCM packet does not fill the 2048-sample FFT window.
        for (int i = 0; i < 1601; i++)
            monitor.AddFrame(packetFrame);
        var levels = monitor.Read()!.Analyze();
        Assert.Equal(AudioMonitorRoute.Pair(3), levels.MonitorRoute);
        Assert.All(levels.Spectrum!, db => Assert.Equal((float)levels.SpectrumFloorDbfs, db));
        Assert.Equal(2048 + 1601, levels.ClipsForChannel(0));
    }

    [Fact]
    public async Task ReceiverEventsFollowSourceTimestampsWhileTheDisplayIsUnattended()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.TimingFaults);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(Timeout);
        TestSignalEvents snapshot;
        do
        {
            await Task.Delay(10, limit.Token);
            snapshot = session.ReadEvents();
        }
        while (snapshot.NoInput != false || snapshot.PreviewSkippedFrames == 0 ||
            snapshot.Events.All(item => item.Kind != CaptureEventKind.SignalRestored));

        // On a slow desktop the display may first observe the recovery in a later cycle.
        Assert.Equal(12 * snapshot.SignalLossCount, snapshot.NoInputFrames);
        Assert.Equal(snapshot.Events.Count(item => item.Kind == CaptureEventKind.FrameGap), snapshot.MissingFrames);
        Assert.Equal(TimeSpan.FromTicks(4_004_000 * snapshot.SignalLossCount), snapshot.SignalLossDuration);
        Assert.Collection(snapshot.Events.TakeLast(3),
            restored =>
            {
                Assert.Equal(CaptureEventKind.SignalRestored, restored.Kind);
                Assert.Equal(TimeSpan.FromTicks(19_019_000), restored.Elapsed);
                Assert.Equal(TimeSpan.FromTicks(4_004_000), restored.SignalLossDuration);
            },
            lost =>
            {
                Assert.Equal(CaptureEventKind.SignalLost, lost.Kind);
                Assert.Equal(TimeSpan.FromTicks(15_015_000), lost.Elapsed);
            },
            gap =>
            {
                Assert.Equal(CaptureEventKind.FrameGap, gap.Kind);
                Assert.Equal(1, gap.MissingFrames);
                Assert.Equal(TimeSpan.FromTicks(10_343_666), gap.Elapsed);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopRejectsLatePaintsAndAudioAndCanBeAwaitedMoreThanOnce(bool waitForPicture)
    {
        var old = TestSignalMonitorSession.Start(TestSignalScenario.MultiChannel, renderScopes: true);
        await using (old)
        {
            if (waitForPicture)
                await WaitForFrameAsync(old);
            var completion = old.StopAsync();
            Assert.Same(completion, old.StopAsync());
            PreviewFrame? frame = null;
            Assert.False(old.TryTakeLatest(ref frame));
            Assert.Null(old.AudioLevels);
            Assert.Null(old.AudioSpectrum);
            old.VisitScopes(_ => Assert.Fail("Stopped run presented a queued scope."));
            await completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
            Assert.True(old.Completion.IsCompletedSuccessfully);
        }

        await using var next = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await WaitForFrameAsync(next);
        Assert.Equal(2, next.AudioLevels!.ChannelCount);
        PreviewFrame? stale = null;
        Assert.False(old.TryTakeLatest(ref stale));
        Assert.Null(old.AudioLevels);
        old.VisitScopes(_ => Assert.Fail("Starting the next run reactivated the old scopes."));
    }

    private static async Task<PreviewFrame> WaitForFrameAsync(TestSignalMonitorSession session, Func<PreviewFrame, bool>? matches = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(Timeout);
        PreviewFrame? frame = null;
        while (!session.TryTakeLatest(ref frame) || matches is not null && !matches(frame!))
        {
            if (session.Completion.IsCompleted)
                await session.Completion;
            await Task.Delay(5, limit.Token);
        }
        return frame!;
    }

    private static async Task<VideoScopes> WaitForScopesAsync(TestSignalMonitorSession session, int width, int height,
        Func<VideoScopes, bool>? matches = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(Timeout);
        while (true)
        {
            VideoScopes? snapshot = null;
            session.VisitScopes(scopes =>
            {
                if (scopes.Raster.WaveWidth == width && scopes.Raster.WaveHeight == height && (matches is null || matches(scopes)))
                    snapshot = scopes with { LumaWaveform = [.. scopes.LumaWaveform], Vectorscope = [.. scopes.Vectorscope] };
            });
            if (snapshot is not null)
                return snapshot;
            await Task.Delay(5, limit.Token);
        }
    }
}
