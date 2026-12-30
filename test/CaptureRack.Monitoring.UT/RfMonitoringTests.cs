using System.Numerics;
using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.Monitoring.Rf;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public class RfMonitoringTests
{
    [Fact]
    public void ConsumersResolveThePortableMonitoringTypes()
    {
        Type[] types =
        [
            typeof(RfFftAnalyzer), typeof(RfFftFrame), typeof(RfPeakBallistics),
            typeof(BroadcastMeterBallistics), typeof(MultiChannelMeterBallistics),
            typeof(AudioMeterDisplayMode), typeof(MultiChannelMeterPolicy), typeof(MultiChannelActivityTracker)
        ];
        Assert.All(types, type => Assert.Equal("CaptureRack.Monitoring", type.Assembly.GetName().Name));
    }

    [Fact]
    public void SynchronousFftRejectsInvalidWindowsAndCalibration()
    {
        Assert.Throws<ArgumentException>("trace", () => RfFftAnalyzer.Compute([], [], 512, 40_000_000));
        Assert.Throws<ArgumentException>("trace", () => RfFftAnalyzer.Compute([0, 1, 2], [], 512, 40_000_000));
        Assert.Throws<ArgumentOutOfRangeException>("rate", () => RfFftAnalyzer.Compute(new int[4], [], 512, -1));
        Assert.Throws<ArgumentOutOfRangeException>("fullScale", () => RfFftAnalyzer.Compute(new int[4], [], 0, 40_000_000));
    }

    [Fact]
    public void MultiChannelMeterUsesIndependentClipLatchesAndFrameBasedHold()
    {
        var meter = new MultiChannelMeterBallistics();
        var input = new StereoLevels(0, 0, 0, 0, null, null)
        {
            ChannelCount = 5,
            ChannelPeaks = [0, 0, 0, 1, 0.1],
            ChannelClips = [0, 0, 0, 4, 7]
        };
        meter.UpdateInput(input);
        meter.StepFrame();
        Assert.Equal(1, meter.NormalizedLevel(3));
        Assert.Equal(2.0 / 3.0, meter.NormalizedLevel(4), precision: 9);
        meter.ResetClipLatch(3);
        meter.UpdateInput(input with { ChannelPeaks = new double[5], ChannelClips = [0, 0, 0, 2, 8] });
        Assert.Equal(2, meter.VisibleClips(3));
        Assert.Equal(8, meter.VisibleClips(4));
        meter.StepFrame();
        Assert.Equal(1 - 0.42 / 60, meter.NormalizedLevel(3), precision: 9);
        for (int i = 1; i < 72; i++)
            meter.StepFrame();
        Assert.Equal(1, meter.NormalizedPeakHold(3));
        meter.StepFrame();
        Assert.Equal(1 - 0.22 / 60, meter.NormalizedPeakHold(3), precision: 9);
        Assert.Equal((40 - 0.22) / 60, meter.NormalizedPeakHold(4), precision: 9);
        meter.Reset();
        Assert.Equal(0, meter.VisibleClips(4));
        Assert.Equal(0, meter.NormalizedPeakHold(3));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CalibratedSpectrumMatchesHannWindowedDftInEveryBin(bool iq)
    {
        // The analyzer uses the largest power-of-two prefix and zero-pads a short Q channel.
        int[] trace = [18, 71, -42, 12, 84, -39, 17, -12, 125, -128, 127];
        int[] q = iq ? [-77, -26, 65, 16, 50] : [];
        const int scale = 128, rate = 1024000, n = 8;
        var frame = RfFftAnalyzer.Compute(trace, q, scale, rate, sequence: 42);
        Assert.Equal(iq, frame.IsIq);
        Assert.Equal(iq ? -512000 : 0, frame.StartHz);
        Assert.Equal(512000, frame.EndHz);
        Assert.Equal(42, frame.Sequence);
        Assert.Equal(iq ? 9 : 5, frame.Levels.Length);

        for (int bin = 0; bin < frame.Levels.Length; bin++)
        {
            int frequency = iq ? bin - n / 2 : bin;
            var sum = Complex.Zero;
            for (int i = 0; i < n; i++)
            {
                double window = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1));
                var sample = new Complex(trace[i], i < q.Length ? q[i] : 0);
                sum += sample * Complex.FromPolarCoordinates(window, -2 * Math.PI * frequency * i / n);
            }
            double gain = !iq && bin > 0 && bin < n / 2 ? 2 : 1;
            double db = 20 * Math.Log10(sum.Magnitude * gain / (scale * 3.5));
            Assert.Equal(db, frame.Levels[bin], precision: 4);
        }
    }

    [Fact]
    public void SilentFrameAndInvalidWorkerRequestsKeepTheirOriginalSemantics()
    {
        var analyzer = new RfFftAnalyzer();
        analyzer.Request([0, 0, 0], null, 128, 1024000);
        analyzer.Request(new int[8], null, 0, 1024000);
        analyzer.Request(new int[8], null, 128, 0);
        Assert.Null(analyzer.PeekLatest());

        var frame = RfFftAnalyzer.Compute(new int[8], [], 128, 1024000);
        Assert.All(frame.Levels, level => Assert.Equal(-120f, level));
    }

    [Fact]
    public void RfRailsKeepExtremaBetweenPaintsAndCountNewClipsAcrossSessionRestart()
    {
        var meter = new RfPeakBallistics();
        Assert.Equal((true, false), meter.UpdateInput(-128, 511, 512, 3, 0, 255.5, 128));
        Assert.Equal((false, true), meter.UpdateInput(-512, 0, 512, 3, 5, 0, 256));
        Assert.Equal(0.5, meter.PositiveNormalized);
        Assert.Equal(0.5, meter.NegativeNormalized);
        Assert.Equal(1, meter.PositivePeakHold);
        Assert.Equal(1, meter.NegativePeakHold);

        meter.ResetPositiveClipLatch();
        Assert.Equal(0, meter.VisiblePositiveClips);
        Assert.Equal(5, meter.VisibleNegativeClips);
        Assert.Equal((false, false), meter.UpdateInput(0, 0, 512, 0, 0, 0, 0));
        Assert.Equal((true, true), meter.UpdateInput(0, 0, 512, 1, 2, 0, 0));
        Assert.Equal(1, meter.VisiblePositiveClips);
        Assert.Equal(2, meter.VisibleNegativeClips);

        for (int i = 0; i < 54; i++)
            meter.StepFrame();
        Assert.Equal(0, meter.PositiveNormalized);
        Assert.Equal(0, meter.NegativeNormalized);
        Assert.Equal(1, meter.PositivePeakHold);
        Assert.Equal(1, meter.NegativePeakHold);
        meter.StepFrame();
        Assert.Equal(0.988, meter.PositivePeakHold, precision: 9);
        Assert.Equal(0.988, meter.NegativePeakHold, precision: 9);
        meter.Reset();
        Assert.Equal(0, meter.PositivePeakHold);
        Assert.Equal(0, meter.NegativePeakHold);
        Assert.Equal(0, meter.VisiblePositiveClips);
        Assert.Equal(0, meter.VisibleNegativeClips);
    }

    [Fact]
    public async Task DisplayRequestsShareOneCadenceAndResetImmediatelyOnSeek()
    {
        var clock = new SpectrumClock();
        var analyzer = new RfFftAnalyzer(clock);
        var interval = RfFftAnalyzer.DisplayInterval;
        int[] trace = [0, 256, 0, -256, 0, 256, 0, -256];
        bool Submit() => analyzer.TryRequestLatest([.. trace], null, 512, 128000, interval);
        Assert.Equal(TimeSpan.FromMilliseconds(40), interval);
        Assert.False(analyzer.TryRequestLatest([], null, 512, 128000, interval));
        Assert.True(Submit());
        await analyzer.WhenIdleAsync().WaitAsync(TestContext.Current.CancellationToken);
        var initial = analyzer.PeekLatest()!;
        Assert.False(Submit());
        clock.Milliseconds = 39;
        Assert.False(Submit());
        Assert.Same(initial, analyzer.PeekLatest());
        clock.Milliseconds = 40;
        Assert.True(Submit());
        await analyzer.WhenIdleAsync().WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(initial.Sequence + 1, analyzer.PeekLatest()!.Sequence);
        Assert.False(Submit());
        // An explicit final window bypasses the cadence. It also starts the next interval.
        clock.Milliseconds = 65;
        analyzer.Request(trace, null, 512, 128000);
        await analyzer.WhenIdleAsync().WaitAsync(TestContext.Current.CancellationToken);
        clock.Milliseconds = 80;
        Assert.False(Submit());
        analyzer.Reset();
        Assert.Null(analyzer.PeekLatest());
        Assert.True(Submit());
        await analyzer.WhenIdleAsync().WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(initial.Sequence + 3, analyzer.PeekLatest()!.Sequence);
    }

    [Fact]
    public async Task ReceiverPaintRetriesTheFinalWindowOnceWhenInputStalls()
    {
        var clock = new SpectrumClock();
        var analyzer = new RfFftAnalyzer(clock);
        int[] first = [128, 0, -128, 0, 128, 0, -128, 0];
        int[] final = [128, -128, 128, -128, 128, -128, 128, -128];
        bool Paint(int[] trace) => analyzer.TryRequestLatest(trace, null, 256, 8000, RfFftAnalyzer.DisplayInterval);
        Assert.True(Paint(first));
        clock.Milliseconds = 39;
        Assert.False(Paint(final));
        clock.Milliseconds = 40;
        Assert.True(Paint(final));
        await analyzer.WhenIdleAsync().WaitAsync(TestContext.Current.CancellationToken);
        var frame = analyzer.PeekLatest()!;
        Assert.Equal(RfFftAnalyzer.Compute(final, [], 256, 8000).Levels, frame.Levels);
        clock.Milliseconds = 80;
        Assert.False(Paint(final));
        Assert.Same(frame, analyzer.PeekLatest());
        analyzer.Reset();
        Assert.True(Paint(final));
        await analyzer.WhenIdleAsync().WaitAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WaveformRefreshTracksOnlyPaintedWindowsAndResetsOnSelection(bool iq)
    {
        var refresh = new RfWaveformRefresh();
        var first = Window(iq);
        var second = Window(iq);
        Assert.True(refresh.TryPaint(first, 1, paced: true));
        Assert.False(refresh.TryPaint(second, 33, paced: true));
        Assert.True(refresh.TryPaint(second, 34, paced: true));
        Assert.False(refresh.TryPaint(second, 80, paced: true));
        Assert.False(refresh.TryPaint(second, 81, paced: false));
        refresh.Reset();
        Assert.True(refresh.TryPaint(second, 82, paced: true));
        refresh.Reset();
        Assert.True(refresh.TryPaint(first, 83, paced: true));
    }

    [Fact]
    public void UnpacedWindowBypassesPlaybackDelayAndStartsANewInterval()
    {
        var refresh = new RfWaveformRefresh();
        var adc = Window(false);
        var iq = Window(true);
        Assert.True(refresh.TryPaint(adc, 100, paced: true));
        Assert.True(refresh.TryPaint(iq, 102, paced: false));
        Assert.True(refresh.TryPaint(adc, 103, paced: false));
        Assert.False(refresh.TryPaint(iq, 135, paced: true));
        Assert.True(refresh.TryPaint(iq, 136, paced: true));
    }

    [Theory]
    [InlineData(false, 20_000_000)]
    [InlineData(true, 1_024_000)]
    public async Task SpectrumFromMeasurementMatchesTheOriginalChannelsAndCalibration(bool iq, int rate)
    {
        var window = Window(iq);
        var analyzer = new RfFftAnalyzer();
        Assert.True(analyzer.TryRequestLatest(window, rate, TimeSpan.Zero));
        await analyzer.WhenIdleAsync().WaitAsync(TestContext.Current.CancellationToken);
        var actual = Assert.IsType<RfFftFrame>(analyzer.PeekLatest());
        var expected = RfFftAnalyzer.Compute(window.A.Trace, window.B?.Trace ?? [], window.FullScale, rate);
        Assert.Equal(iq, actual.IsIq);
        Assert.Equal(expected.StartHz, actual.StartHz);
        Assert.Equal(expected.EndHz, actual.EndHz);
        Assert.Equal(expected.Levels, actual.Levels);
        Assert.False(analyzer.TryRequestLatest(window with { Frames = 16 }, rate, TimeSpan.Zero));
        Assert.True(analyzer.TryRequestLatest(window, rate * 2, TimeSpan.Zero));
        await analyzer.WhenIdleAsync().WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2 * expected.EndHz, analyzer.PeekLatest()!.EndHz);
    }

    private static RfMeasurement Window(bool iq) => new(8, iq ? 128 : 512,
        new(-96, 96, 0, 0, [96, 0, -96, 0, 96, 0, -96, 0]),
        iq ? new(-64, 64, 0, 0, [0, 64, 0, -64, 0, 64, 0, -64]) : null);

    private sealed class SpectrumClock : TimeProvider
    {
        public long Milliseconds { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    [Fact]
    public async Task RfFftAnalyzerMeasuresHalfScaleCarrierAndResetsCleanly()
    {
        const int length = 4096;
        const int rate = 40_000_000;
        const int fullScale = 512;
        var trace = new int[length];
        for (int i = 0; i < length; i++)
            trace[i] = (int)Math.Round(256 * Math.Sin(2 * Math.PI * 5_000_000d * i / rate));

        var direct = RfFftAnalyzer.Compute(trace, [], fullScale, rate);
        Assert.False(direct.IsIq);
        Assert.Equal(0, direct.StartHz);
        Assert.Equal(20_000_000, direct.EndHz);
        int peakBin = Array.IndexOf(direct.Levels, direct.Levels.Max());
        Assert.Equal(512, peakBin);
        Assert.InRange(direct.Levels[peakBin], -6.15f, -5.90f);

        var analyzer = new RfFftAnalyzer();
        analyzer.Request(trace, null, fullScale, rate);
        RfFftFrame? asyncFrame = null;
        long seen = -1;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && asyncFrame is null)
        {
            asyncFrame = analyzer.TryTakeLatest(ref seen);
            if (asyncFrame is null)
                await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.NotNull(asyncFrame);
        Assert.Equal(direct.Levels[peakBin], asyncFrame.Levels[peakBin], 3);
        Assert.Null(analyzer.TryTakeLatest(ref seen));

        analyzer.Reset();
        Assert.Null(analyzer.PeekLatest());
    }

    [Fact]
    public void RfPeakBallisticsAttacksDecaysHoldsPeakAndLatchesClipsIndependently()
    {
        var ballistics = new RfPeakBallistics();
        Assert.Equal(0, ballistics.PositiveNormalized);
        Assert.Equal(0, ballistics.NegativeNormalized);

        var (newPos, newNeg) = ballistics.UpdateInput(minCode: -256, maxCode: 511, fullScale: 512, totalPositiveClips: 3, totalNegativeClips: 0, positiveShortPeak: 128, negativeShortPeak: 64);
        Assert.True(newPos);
        Assert.False(newNeg);
        Assert.Equal(128.0 / 511, ballistics.PositiveNormalized, precision: 3);
        Assert.Equal(0.125, ballistics.NegativeNormalized, precision: 3);
        Assert.Equal(1.0, ballistics.PositivePeakHold, precision: 3);
        Assert.Equal(3, ballistics.VisiblePositiveClips);
        Assert.Equal(0, ballistics.VisibleNegativeClips);

        // Input drops to zero -> displayed level decays smoothly while peak hold stays up initially.
        var (pos2, neg2) = ballistics.UpdateInput(minCode: 0, maxCode: 0, fullScale: 512, totalPositiveClips: 3, totalNegativeClips: 2, positiveShortPeak: 0, negativeShortPeak: 0);
        Assert.False(pos2);
        Assert.True(neg2);
        ballistics.StepFrame();
        Assert.InRange(ballistics.PositiveNormalized, 0.22, 0.24);
        Assert.Equal(1.0, ballistics.PositivePeakHold, precision: 3);

        // After enough frames past hold duration, peak hold also glides down cleanly.
        for (var i = 0; i < 120; i++)
            ballistics.StepFrame();
        Assert.Equal(0, ballistics.PositiveNormalized, precision: 4);
        Assert.True(ballistics.PositivePeakHold < 0.5);

        // Resetting clip latches zeroes visible count without affecting the other rail.
        ballistics.ResetPositiveClipLatch();
        Assert.Equal(0, ballistics.VisiblePositiveClips);
        Assert.Equal(2, ballistics.VisibleNegativeClips);
        ballistics.ResetNegativeClipLatch();
        Assert.Equal(0, ballistics.VisibleNegativeClips);
    }
}
