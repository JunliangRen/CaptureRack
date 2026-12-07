using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class AudioMonitoringTests
{
    [Theory]
    [InlineData(false, true, 1, 2, 0, false, true, null)]
    [InlineData(true, false, 1, 2, 0, false, false, null)]
    [InlineData(true, true, 0, 8, 1, false, false, "3-4")]
    [InlineData(true, true, .005, 2, 0, false, false, null)]
    [InlineData(true, true, .006, 2, 0, false, true, null)]
    [InlineData(true, true, .8, 5, 3, false, true, "5")]
    [InlineData(true, true, 1, 8, 0, true, true, "translated AudioMonitorDownmixShort")]
    public void FullscreenShowsTheSourceListeningChoiceAndEffectiveRoute(bool available, bool enabled, double volume,
        int channels, int pair, bool downmix, bool active, string? badge)
    {
        var route = downmix ? AudioMonitorRoute.Downmix : AudioMonitorRoute.Pair(pair);
        var speaker = FullscreenSpeaker.ForSource(available, enabled, volume, key => "translated " + key, route, channels);
        Assert.Equal(new FullscreenSpeaker(available, active, active ? "translated AudioMonitorOnTooltip" : "translated AudioMonitorOffTooltip", badge), speaker);
    }

    [Theory]
    [InlineData(0, 3, false, false, null)]
    [InlineData(1, 3, false, true, null)]
    [InlineData(2, 0, true, false, null)]
    [InlineData(8, 0, false, false, null)]
    [InlineData(8, 0, false, true, "1-2")]
    [InlineData(8, 3, false, false, "7-8")]
    [InlineData(6, 3, false, false, "5-6")]
    [InlineData(5, 2, false, false, "5")]
    [InlineData(8, 0, true, false, "localized mix")]
    public void RouteBadgeUsesTheEffectivePairAndRequestedLanguage(int channels, int pair, bool downmix, bool meter, string? expected)
    {
        var route = downmix ? AudioMonitorRoute.Downmix : AudioMonitorRoute.Pair(pair);
        Assert.Equal(expected, route.BadgeLabel(channels, key => key == "AudioMonitorDownmixShort" ? "localized mix" : throw new ArgumentException(key), meter));
    }

    [Fact]
    public void BroadcastMeterBallisticsAttackDecayPeakHoldAndIndependentClipReset()
    {
        var meter = new BroadcastMeterBallistics();

        // Instant attack to 0 dBFS on left and -12 dBFS on right.
        meter.UpdateInput(leftPeakLinear: 1.0, rightPeakLinear: Math.Pow(10, -12.0 / 20.0), totalLeftClips: 4, totalRightClips: 2);
        meter.StepFrame();

        Assert.InRange(meter.LeftNormalized, 0.999, 1.0);
        Assert.InRange(meter.LeftPeakNormalized, 0.999, 1.0);
        Assert.InRange(meter.RightNormalized, 0.79, 0.81);
        Assert.Equal(4, meter.VisibleLeftClips);
        Assert.Equal(2, meter.VisibleRightClips);

        // Reset only Left clip latch; Right stays latched and new Left clips increment from 0.
        meter.ResetLeftClipLatch();
        Assert.Equal(0, meter.VisibleLeftClips);
        Assert.Equal(2, meter.VisibleRightClips);

        meter.UpdateInput(leftPeakLinear: 0.0, rightPeakLinear: 0.0, totalLeftClips: 6, totalRightClips: 2);
        Assert.Equal(2, meter.VisibleLeftClips);
        Assert.Equal(2, meter.VisibleRightClips);

        // Drop signal to silence: main bar decays smoothly while peak hold dwells for 72 frames.
        for (var i = 0; i < 40; i++)
            meter.StepFrame();

        Assert.True(meter.LeftNormalized < 0.80, "Main bar should decay smoothly on silence.");
        Assert.InRange(meter.LeftPeakNormalized, 0.999, 1.0);

        // After dwelling past 72 frames, peak hold starts falling.
        for (var i = 0; i < 50; i++)
            meter.StepFrame();

        Assert.True(meter.LeftPeakNormalized < 0.99, "Peak hold should begin falling after 72-frame dwell.");

        // If a new capture session restarts clip counters at 0, baseline auto-resets cleanly.
        meter.UpdateInput(0.0, 0.0, totalLeftClips: 1, totalRightClips: 0);
        Assert.Equal(1, meter.VisibleLeftClips);
        Assert.Equal(0, meter.VisibleRightClips);
    }

    [Fact]
    public void AudioSpectrumUsesTwoDisplayWindowsFromOneThirtyFpsPacket()
    {
        var monitor = new StereoMonitor(CaptureAudioFormat.Pcm16, sampleRate: 48_000);
        for (var i = 0; i < 800; i++)
            monitor.Add(1000, -1000);
        for (var i = 0; i < 800; i++)
            monitor.Add(2000, -2000);

        var first = Assert.IsType<StereoMonitor.AudioWindow>(monitor.ReadForDisplay());
        var second = Assert.IsType<StereoMonitor.AudioWindow>(monitor.ReadForDisplay());
        Assert.Equal(1000 / 32768d, first.Left[^1]);
        Assert.Equal(2000 / 32768d, second.Left[^1]);
        Assert.Null(monitor.ReadForDisplay());
    }

    [Fact]
    public void PcmSpectrumAxesAndFormatCaptionFollowTheInputFormatIndependentlyOfReadings()
    {
        var original = new StereoLevels(0, 0, 0, 0, null, null)
        { SampleRate = 48000, SampleBits = 24, ChannelCount = 8, SpectrumFloorDbfs = -138 };
        Assert.False(original.HasSameSpectrumFormat(null));
        Assert.True(original.HasSameSpectrumFormat(original with { Spectrum = [-6, -12], MonitorRoute = AudioMonitorRoute.Pair(2) }));
        Assert.False(original.HasSameSpectrumFormat(original with { SampleRate = 44100 }));
        Assert.False(original.HasSameSpectrumFormat(original with { SampleBits = 16 }));
        Assert.False(original.HasSameSpectrumFormat(original with { ChannelCount = 2 }));
        Assert.False(original.HasSameSpectrumFormat(original with { SpectrumFloorDbfs = -96 }));
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    public void IntermittentPcmDistinguishesIncompleteWindowsFromDigitalSilence(int rate)
    {
        var monitor = new StereoMonitor(CaptureAudioFormat.Pcm16, sampleRate: (uint)rate);
        var hop = rate / 60;
        for (int i = 0; i < hop - 1; i++) monitor.Add(16000, 16000);
        Assert.Null(monitor.ReadForDisplay());
        monitor.Add(16000, 16000);
        var tone = Assert.IsType<StereoMonitor.AudioWindow>(monitor.ReadForDisplay()).Analyze();
        Assert.Contains(tone.Spectrum!, value => value > tone.SpectrumFloorDbfs + 20);
        Assert.Null(monitor.ReadForDisplay());
        StereoLevels? quiet = null;
        for (int i = 0; i < 8; i++)
        {
            for (int j = 0; j < hop; j++) monitor.Add(0, 0);
            quiet = Assert.IsType<StereoMonitor.AudioWindow>(monitor.ReadForDisplay()).Analyze();
        }
        Assert.NotNull(quiet);
        Assert.NotEmpty(quiet.Spectrum!);
        Assert.All(quiet.Spectrum!, value => Assert.Equal((float)quiet.SpectrumFloorDbfs, value));
        Assert.Null(monitor.ReadForDisplay());
    }

    [Fact]
    public void AudioMonitorRouteClampsByChannelCountAndDefaultsToPairZero()
    {
        Assert.Equal(AudioMonitorMode.Pair, AudioMonitorRoute.Default.Mode);
        Assert.Equal(0, AudioMonitorRoute.Default.PairIndex);
        Assert.Equal(AudioMonitorRoute.Default, AudioMonitorRoute.Pair(3).ClampForChannels(2));
        Assert.Equal(AudioMonitorRoute.Default, AudioMonitorRoute.Downmix.ClampForChannels(2));
        Assert.Equal(AudioMonitorRoute.Pair(3), AudioMonitorRoute.Pair(7).ClampForChannels(8));
        Assert.Equal(AudioMonitorRoute.Downmix, AudioMonitorRoute.Downmix.ClampForChannels(6));
    }

    [Fact]
    public void AudioChannelLayoutHelperDetectsSurroundAndFormatsLabels()
    {
        var layout51 = AudioChannelLayoutHelper.Detect("5.1(side)", 6);
        Assert.Equal(AudioChannelLayout.Surround51, layout51);
        Assert.Equal("C", AudioChannelLayoutHelper.ChannelCode(2, 6, layout51));
        Assert.Equal("LFE", AudioChannelLayoutHelper.ChannelCode(3, 6, layout51));
        Assert.Equal("3-4 (C/LFE)", AudioChannelLayoutHelper.PairShortLabel(1, 6, layout51));

        var layout71 = AudioChannelLayoutHelper.Detect("7.1", 8);
        Assert.Equal(AudioChannelLayout.Surround71, layout71);
        Assert.Equal("Lrs", AudioChannelLayoutHelper.ChannelCode(6, 8, layout71));
        Assert.Equal("Rrs", AudioChannelLayoutHelper.ChannelCode(7, 8, layout71));

        Assert.Equal("M", AudioChannelLayoutHelper.ChannelCode(0, 1, AudioChannelLayout.Mono));
        Assert.Equal("L", AudioChannelLayoutHelper.ChannelCode(0, 2, AudioChannelLayout.Stereo));
        Assert.Equal("8", AudioChannelLayoutHelper.ChannelCode(7, 8, AudioChannelLayout.Unknown));
        Assert.Equal("5-6", AudioChannelLayoutHelper.PairCompactLabel(2, 8));
    }

    [Fact]
    public void AudioMonitorMixerRoutesPairsDownmixesSurroundAndSoftLimits()
    {
        double[] eightCh = [0.2, -0.2, 0.5, -0.5, 0.0, 0.0, 0.0, 0.0];
        var (l1, r1) = AudioMonitorMixer.RouteFrame(eightCh, AudioMonitorRoute.Pair(0), AudioChannelLayout.Unknown, 0b11);
        Assert.Equal(0.2, l1, precision: 6);
        Assert.Equal(-0.2, r1, precision: 6);

        var (l2, r2) = AudioMonitorMixer.RouteFrame(eightCh, AudioMonitorRoute.Pair(1), AudioChannelLayout.Unknown, 0b11);
        Assert.Equal(0.5, l2, precision: 6);
        Assert.Equal(-0.5, r2, precision: 6);

        // Generic downmix uses only active pairs (2 active pairs -> equal-power 1/sqrt(2), NOT attenuated by silent pairs 3-4).
        var (ld, rd) = AudioMonitorMixer.RouteFrame(eightCh, AudioMonitorRoute.Downmix, AudioChannelLayout.Unknown, 0b0011);
        var expectedGeneric = (0.2 + 0.5) / Math.Sqrt(2);
        Assert.Equal(expectedGeneric, ld, precision: 5);
        Assert.Equal(-expectedGeneric, rd, precision: 5);

        // ITU-R BS.775 5.1 surround downmix: L + 0.707*C + 0.707*Ls.
        double[] surround51 = [0.2, 0.1, 0.4, 0.9, 0.2, 0.3];
        var (ls, rs) = AudioMonitorMixer.RouteFrame(surround51, AudioMonitorRoute.Downmix, AudioChannelLayout.Surround51, 0b111);
        const double coef = 0.7071067811865475;
        Assert.Equal(0.2 + 0.4 * coef + 0.2 * coef, ls, precision: 5);
        Assert.Equal(0.1 + 0.4 * coef + 0.3 * coef, rs, precision: 5);

        // Soft limiter stays transparent below 0.85 and caps extreme sums <= 1.0.
        Assert.Equal(0.5, AudioMonitorMixer.SoftLimit(0.5), precision: 6);
        var hot = AudioMonitorMixer.SoftLimit(2.5);
        Assert.InRange(hot, 0.95, 1.0);
        Assert.Equal(-hot, AudioMonitorMixer.SoftLimit(-2.5), precision: 6);
    }

    [Theory]
    [InlineData(0, 0.25, 0)]
    [InlineData(1, 0, 0.25)]
    [InlineData(2, 0.1767766953, 0.1767766953)]
    [InlineData(3, 0, 0)]
    [InlineData(4, 0.1767766953, 0)]
    [InlineData(5, 0, 0.1767766953)]
    [InlineData(6, 0.1767766953, 0)]
    [InlineData(7, 0, 0.1767766953)]
    public void Surround71SpeakerImpulsesReachExpectedMonitorChannels(int channel, double left, double right)
    {
        var frame = new double[8];
        frame[channel] = 0.25;
        var (actualLeft, actualRight) = AudioMonitorMixer.RouteFrame(frame, AudioMonitorRoute.Downmix, AudioChannelLayout.Surround71, 0);
        Assert.Equal(left, actualLeft, precision: 9);
        Assert.Equal(right, actualRight, precision: 9);
    }

    [Fact]
    public void UnpairedLastChannelIsAudibleOnBothMonitorChannels()
    {
        double[] frame = [0.1, -0.2, 0.3];
        Assert.Equal((0.3, 0.3), AudioMonitorMixer.RouteFrame(frame, AudioMonitorRoute.Pair(1), AudioChannelLayout.Unknown, 0));
        Assert.Equal((0.3, 0.3), AudioMonitorMixer.RouteFrame(frame, AudioMonitorRoute.Downmix, AudioChannelLayout.Unknown, 0b10));
        Assert.Equal((0.1, -0.2), AudioMonitorMixer.RouteFrame(frame, AudioMonitorRoute.Downmix, AudioChannelLayout.Unknown, 0));
    }

    [Fact]
    public void StereoMonitorTracksAllChannelsAndRoutesMonitoredPairToSpectrumAndPhase()
    {
        var monitor = new StereoMonitor(CaptureAudioFormat.Pcm16, 48_000, channels: 8) { Route = AudioMonitorRoute.Pair(1) };

        short[] frame = new short[8];
        for (var i = 0; i < 1600; i++)
        {
            frame[0] = 2000;
            frame[1] = -2000;
            frame[2] = 16000;
            frame[3] = 16000; // In-phase on Ch 3-4
            frame[4] = short.MaxValue; // Clip on Ch 5
            frame[5] = 0;
            frame[6] = 0;
            frame[7] = 0;
            monitor.AddFrame(frame);
        }

        var levels = Assert.IsType<StereoMonitor.AudioWindow>(monitor.ReadForDisplay()).Analyze();
        Assert.Equal(8, levels.ChannelCount);
        Assert.Equal(AudioMonitorRoute.Pair(1), levels.MonitorRoute);
        Assert.Equal(16000 / 32768.0, levels.LeftPeak, precision: 4);
        Assert.Equal(16000 / 32768.0, levels.RightPeak, precision: 4);
        Assert.NotNull(levels.PhaseCorrelation);
        Assert.True(levels.PhaseCorrelation > 0.99);
        Assert.Equal(2000 / 32768.0, levels.PeakForChannel(0), precision: 4);
        Assert.Equal(0, levels.PeakForChannel(6), precision: 6);
        Assert.True(levels.ClipsForChannel(4) >= 1600);
        Assert.Equal(0, levels.ClipsForChannel(0));
    }

    [Theory]
    [InlineData(5, 4)]
    [InlineData(8, 7)]
    [InlineData(16, 15)]
    public void RouteActivityUsesMeasuredChannelsAndClearsAfterHoldOrInputChange(int channels, int hotChannel)
    {
        var tracker = new MultiChannelActivityTracker();
        var peaks = new double[channels];
        peaks[hotChannel] = 0.25;
        var signal = new StereoLevels(0, 0, 0, 0, null, null) { ChannelCount = channels, ChannelPeaks = peaks };
        var silence = signal with { ChannelPeaks = new double[channels] };
        var activeMask = 1 | (1 << (hotChannel / 2));
        void Observe(StereoLevels levels, int count)
        {
            for (int i = 0; i < count; i++) tracker.Observe(levels);
        }

        Observe(signal, MultiChannelMeterPolicy.DefaultAttackFrames - 1);
        Assert.Equal(1, tracker.ActivePairMask(channels));
        tracker.Observe(signal);
        Assert.Equal(activeMask, tracker.ActivePairMask(channels));
        Observe(silence, MultiChannelMeterPolicy.DefaultHoldFrames - 1);
        Assert.Equal(activeMask, tracker.ActivePairMask(channels));
        tracker.Observe(silence);
        Assert.Equal(1, tracker.ActivePairMask(channels));

        Observe(signal, MultiChannelMeterPolicy.DefaultAttackFrames);
        tracker.Observe(silence with { ChannelCount = 2 });
        Assert.Equal(1, tracker.ActivePairMask(channels));
        Observe(signal, MultiChannelMeterPolicy.DefaultAttackFrames);
        tracker.Reset();
        Assert.Equal(1, tracker.ActivePairMask(channels));
    }

    [Fact]
    public void MultiChannelMeterPolicyAndActivityTrackerExpandWithHysteresisAndClipLatch()
    {
        var tracker = new MultiChannelActivityTracker(attackFrames: 3, holdFrames: 4);
        var ballistics = new MultiChannelMeterBallistics();

        static StereoLevels MakeLevels(double p34, long clip56 = 0) =>
            new(0.2, 0.2, 0, 0, 1.0, null)
            {
                ChannelCount = 8,
                ChannelLayout = AudioChannelLayout.Unknown,
                MonitorRoute = AudioMonitorRoute.Default,
                ChannelPeaks = [0.2, 0.2, p34, p34, 0, 0, 0, 0],
                ChannelClips = [0, 0, 0, 0, clip56, 0, 0, 0]
            };

        Span<bool> clipped = stackalloc bool[4];

        // Initially quiet on Ch 3-8 -> Auto shows only Ch 1-2.
        var quiet = MakeLevels(0);
        tracker.Observe(quiet);
        ballistics.UpdateInput(quiet);
        ballistics.FillClippedPairs(clipped);
        Assert.Equal([0, 1], MultiChannelMeterPolicy.ComputeVisibleChannels(8, AudioMeterDisplayMode.Auto, AudioMonitorRoute.Default, tracker.ActivePairs, clipped));

        // 2 frames of signal on Ch 3-4 (< attack=3) does not pop open yet (glitch filter).
        tracker.Observe(MakeLevels(0.1));
        tracker.Observe(MakeLevels(0.1));
        Assert.Equal([0, 1], MultiChannelMeterPolicy.ComputeVisibleChannels(8, AudioMeterDisplayMode.Auto, AudioMonitorRoute.Default, tracker.ActivePairs, clipped));

        // 3rd frame reaches attack -> expands to Ch 1-4.
        tracker.Observe(MakeLevels(0.1));
        Assert.Equal([0, 1, 2, 3], MultiChannelMeterPolicy.ComputeVisibleChannels(8, AudioMeterDisplayMode.Auto, AudioMonitorRoute.Default, tracker.ActivePairs, clipped));

        // Goes silent: stays expanded for holdFrames-1 (3 frames) without collapsing.
        for (var i = 0; i < 3; i++)
        {
            tracker.Observe(quiet);
            Assert.Equal([0, 1, 2, 3], MultiChannelMeterPolicy.ComputeVisibleChannels(8, AudioMeterDisplayMode.Auto, AudioMonitorRoute.Default, tracker.ActivePairs, clipped));
        }
        // 4th silent frame completes hold -> collapses back to Ch 1-2.
        tracker.Observe(quiet);
        Assert.Equal([0, 1], MultiChannelMeterPolicy.ComputeVisibleChannels(8, AudioMeterDisplayMode.Auto, AudioMonitorRoute.Default, tracker.ActivePairs, clipped));

        // Clip on Ch 5 forces Ch 5-6 visible even when silent until clip latch is reset.
        var withClip = MakeLevels(0, clip56: 5);
        ballistics.UpdateInput(withClip);
        ballistics.FillClippedPairs(clipped);
        Assert.Equal([0, 1, 4, 5], MultiChannelMeterPolicy.ComputeVisibleChannels(8, AudioMeterDisplayMode.Auto, AudioMonitorRoute.Default, tracker.ActivePairs, clipped));

        ballistics.ResetClipLatch(4);
        ballistics.FillClippedPairs(clipped);
        Assert.Equal([0, 1], MultiChannelMeterPolicy.ComputeVisibleChannels(8, AudioMeterDisplayMode.Auto, AudioMonitorRoute.Default, tracker.ActivePairs, clipped));

        // Selecting Ch 7-8 as monitor route forces Ch 7-8 visible in Auto, and only Ch 7-8 in MonitoredPair.
        Assert.Equal([0, 1, 6, 7], MultiChannelMeterPolicy.ComputeVisibleChannels(8, AudioMeterDisplayMode.Auto, AudioMonitorRoute.Pair(3), tracker.ActivePairs, clipped));
        Assert.Equal([6, 7], MultiChannelMeterPolicy.ComputeVisibleChannels(8, AudioMeterDisplayMode.MonitoredPair, AudioMonitorRoute.Pair(3), tracker.ActivePairs, clipped));
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], MultiChannelMeterPolicy.ComputeVisibleChannels(8, AudioMeterDisplayMode.All, AudioMonitorRoute.Default, tracker.ActivePairs, clipped));
    }

    [Theory]
    [InlineData(CaptureAudioFormat.Pcm16)]
    [InlineData(CaptureAudioFormat.Pcm32)]
    public void MeterReportsSourceChannelClipsAndSelectedPairPeaks(CaptureAudioFormat format)
    {
        var meter = new StereoMonitor(format, channels: 4) { Route = AudioMonitorRoute.Pair(1) };
        if (format == CaptureAudioFormat.Pcm16)
            meter.AddFrame(new short[] { short.MinValue, 0, 8192, -16384 });
        else
            meter.AddFrame([int.MinValue, 0, 1 << 29, -(1 << 30)]);

        var levels = Assert.IsType<StereoLevels>(meter.ReadMeterLevels());
        Assert.Equal((0.25, 0.5), (levels.LeftPeak, levels.RightPeak));
        Assert.Equal((uint)format, levels.SampleBits);
        Assert.Equal(1, levels.ClipsForChannel(0));
        Assert.Equal(1, levels.TotalClips);
        Assert.Equal((0L, 0L), (levels.LeftClips, levels.RightClips));
    }
}
