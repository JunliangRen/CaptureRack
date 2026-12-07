using CaptureRack.Core.Settings;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class VideoScopeSelectionTests
{
    private sealed record Profile : DesktopPreferences;

    [Theory]
    [InlineData("RgbParade", "Ire", VideoScopeWaveformMode.RgbParade, true)]
    [InlineData("rgbPARADE", "code", VideoScopeWaveformMode.RgbParade, false)]
    [InlineData("luma", "IRE", VideoScopeWaveformMode.Luma, true)]
    [InlineData("Luma", "Code", VideoScopeWaveformMode.Luma, false)]
    [InlineData("invalid", "Ire", VideoScopeWaveformMode.Luma, true)]
    [InlineData("RgbParade", "invalid", VideoScopeWaveformMode.RgbParade, false)]
    [InlineData(null, null, VideoScopeWaveformMode.Luma, false)]
    [InlineData("1", "1", VideoScopeWaveformMode.Luma, false)]
    public void RestoresEachAxisIndependentlyUsingTheNativeSettingsContract(
        string? waveform, string? scale, VideoScopeWaveformMode expectedMode, bool expectedIre)
    {
        var settings = new Profile { ScopeWaveformMode = waveform!, ScopeLumaScale = scale! };
        Assert.Equal(new(expectedMode, expectedIre), VideoScopeSelection.From(settings));
    }
}
