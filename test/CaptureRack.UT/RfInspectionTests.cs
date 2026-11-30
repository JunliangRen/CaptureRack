using CaptureRack.App;
using Xunit;

namespace CaptureRack.UT;

public class RfInspectionTests
{
    [Fact]
    public void RawPlaybackUsesRecorderRateAfterTapeLabel()
    {
        var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_5msps_CaptureRack_DdD_40.000msps.s16");
        try
        {
            File.WriteAllBytes(file, [0, 0, 64, 0]);
            var input = CaptureRack.SignalCapture.RfPlaybackFile.Open(file, null);
            Assert.Equal(40_000_000, input.Rate);
            long position = -1;
            input.Play(1, null, _ => { }, (buffer, length, first) =>
            {
                position = first;
                Assert.Equal(2, length);
                Assert.Equal(64, buffer[0]);
            }, TestContext.Current.CancellationToken);
            Assert.Equal(1, position);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void HeadSwitchRequiresAnEdgeAndContiguousHistory()
    {
        const int rate = 20_000_000;
        var trigger = new RfSwitchTrigger();
        var data = new short[64_000];
        var field = TimeSpan.FromMilliseconds(2);
        trigger.Add(data, 0);
        Assert.Null(trigger.Find(field, rate));
        for (int i = 0; i < data.Length; i++)
            data[i] = (short)((i % 2 == 0 ? 1 : -1) * (i < 39_000 ? 100 : 1200));
        trigger.Add(data, 0);
        var trace = Assert.IsType<short[]>(trigger.Find(field, rate));
        Assert.Equal(100, Math.Abs(trace[0]));
        Assert.Equal(1200, Math.Abs(trace[^1]));
        trigger.Add(data, 500_000);
        Assert.Null(trigger.Find(field, rate));
    }

    [Fact]
    public void SharedPlaybackClockAccountsForPartialPacketsAtSourceRate()
    {
        Assert.Equal(9_000_000, CaptureRack.Audio.WasapiPlayback.MediaTicksAt(10_000_000, 4800, 48000));
        Assert.Equal(9_000_000, CaptureRack.Audio.WasapiPlayback.MediaTicksAt(10_000_000, 4410, 44100));
        Assert.Equal(10_000_000, CaptureRack.Audio.WasapiPlayback.MediaTicksAt(10_000_000, 0, 44100));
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
}
