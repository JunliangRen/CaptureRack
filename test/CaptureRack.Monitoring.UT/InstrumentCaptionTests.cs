using System.Globalization;
using CaptureRack.Audio;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class InstrumentCaptionTests
{
    private static string Label(string key) => key switch
    {
        "EventsCountBadge" => "events {0:N0}",
        "VideoLockSummary" => "losses {0:N0} for {1:F3}s",
        "AudioMonitorDownmixShort" => "MIX",
        _ => key
    };

    [Theory]
    [InlineData(1, 0, true, "")]
    [InlineData(2, 5, false, "")]
    [InlineData(8, 2, false, " · Ch 5-6")]
    [InlineData(8, 15, false, " · Ch 7-8")]
    [InlineData(5, 5, false, " · Ch 5")]
    [InlineData(6, 0, true, " · MIX")]
    public void SpectrumDescribesTheDisplayedPcmAndClampsItsRoute(int channels, int pair, bool mix, string suffix)
    {
        var audio = new StereoLevels(0, 0, 0, 0, null, null) { ChannelCount = channels, SampleBits = 16, SampleRate = 44100 };
        var route = mix ? AudioMonitorRoute.Downmix : AudioMonitorRoute.Pair(pair);
        var actual = InstrumentCaption.For(SplitSecondaryInstrument.Spectrum, audio, route, default, Label, CultureInfo.InvariantCulture);
        Assert.Equal(new InstrumentCaption("SpectrumTitle", $"16-bit · {44.1:0.##} kHz" + suffix), actual);
    }

    [Theory]
    [InlineData(0, 0, 0, "")]
    [InlineData(3, 0, 0, "events 3")]
    [InlineData(3, 2, 0, "losses 2 for 0,000s")]
    [InlineData(0, 0, 1250, "losses 0 for 1,250s")]
    [InlineData(9, 1, 175, "losses 1 for 0,175s")]
    public void LockHistoryTakesPrecedenceAndUsesInterfaceLanguage(int count, long losses, int milliseconds, string expected)
    {
        var events = (count, losses, TimeSpan.FromMilliseconds(milliseconds));
        var caption = InstrumentCaption.For(SplitSecondaryInstrument.Events, null, default, events, Label,
            CultureInfo.GetCultureInfo("de-DE"));
        Assert.Equal(new InstrumentCaption("EventsTab", expected), caption);
    }

    [Theory]
    [InlineData(SplitSecondaryInstrument.Vector, "VectorHeading", "VectorAxes")]
    [InlineData(SplitSecondaryInstrument.Spectrum, "SpectrumTitle", "")]
    [InlineData(SplitSecondaryInstrument.Events, "EventsTab", "")]
    public void IdlePanelsUseTheirOwnTitleAndClearThePreviousMeasurement(SplitSecondaryInstrument panel,
        string title, string subtitle) =>
        Assert.Equal(new InstrumentCaption(title, subtitle),
            InstrumentCaption.For(panel, null, default, default, Label, CultureInfo.InvariantCulture));
}
