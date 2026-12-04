using System.Globalization;
using CaptureRack.App;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class VideoScopeLabelsTests
{
    private static string Label(string key) => key switch
    {
        "LumaNative" => "native {0} {1}",
        "LumaScaled" => "scaled {0} {1} {2}",
        "LumaPlotRange" => "range {0}",
        "ScopeLumaOutOfRange" => "outside {0:P2}",
        _ => key
    };

    [Theory]
    [InlineData(false, false, null, null, "LumaWaiting", "LumaHeading")]
    [InlineData(true, true, null, null, "LumaWaiting", "LumaHeading")]
    [InlineData(false, false, 8, 8, "native 255 8", "range 255")]
    [InlineData(false, false, 10, 10, "native 1023 10", "range 1023")]
    [InlineData(false, false, 10, 8, "scaled 1023 10 8", "range 1023")]
    [InlineData(false, true, 10, 8, "Y′ 0–100 IRE (8-bit)", "LumaHeading")]
    [InlineData(true, true, 10, 8, "R · G · B · 0–100 IRE", "RgbParadeHeading")]
    [InlineData(true, false, 10, 10, "R · G · B · 0–255", "RgbParadeHeading")]
    public void CaptionAndAccessibleNameUseDisplayedScaleAndInputPrecision(bool parade, bool ire, int? bits,
        int? input, string description, string name)
    {
        var axis = new VideoScopeAxis(parade ? VideoScopeWaveformMode.RgbParade : VideoScopeWaveformMode.Luma, ire, bits);
        Assert.Equal((description, name), VideoScopeLabels.Scale(axis, input, Label, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(null, false, false, "ScopeWaiting", null)]
    [InlineData(0d, false, false, "outside 0,00 %", TelemetrySeverity.Normal)]
    [InlineData(.049, false, false, "outside 4,90 %", TelemetrySeverity.Caution)]
    [InlineData(.05, false, false, "outside 5,00 %", TelemetrySeverity.Danger)]
    [InlineData(.1, true, false, "ScopeNoInput", TelemetrySeverity.Caution)]
    [InlineData(.1, false, true, "ScopeNoInput", TelemetrySeverity.Caution)]
    public void RangeUsesSourceLockBeforeCachedSamplesAndFormatsForTheDisplayCulture(double? fraction,
        bool sourceLost, bool scopeLost, string text, TelemetrySeverity? severity)
    {
        var scopes = new VideoScopes([], [], scopeLost) { LumaOutsideLegalFraction = fraction };
        var (actualText, actualSeverity) = VideoScopeLabels.Range(scopes, sourceLost, Label, CultureInfo.GetCultureInfo("fr-FR"));
        Assert.Equal(text, actualText.Replace('\u00a0', ' '));
        Assert.Equal(severity, actualSeverity);
    }

    [Fact]
    public void SourceCanLoseLockBeforeTheFirstScopeArrives()
    {
        Assert.Equal(("ScopeNoInput", (TelemetrySeverity?)TelemetrySeverity.Caution),
            VideoScopeLabels.Range(null, true, Label, CultureInfo.InvariantCulture));
        Assert.Equal(("ScopeWaiting", (TelemetrySeverity?)null),
            VideoScopeLabels.Range(null, false, Label, CultureInfo.InvariantCulture));
    }
}
