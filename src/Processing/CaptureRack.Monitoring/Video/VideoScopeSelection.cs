using CaptureRack.Core.Settings;
using CaptureRack.DeckLink;

namespace CaptureRack.Monitoring.Video;

public readonly record struct VideoScopeSelection(VideoScopeWaveformMode Mode, bool Ire)
{
    public static VideoScopeSelection From(DesktopPreferences settings) => new(
        string.Equals(settings.ScopeWaveformMode, "RgbParade", StringComparison.OrdinalIgnoreCase)
            ? VideoScopeWaveformMode.RgbParade : VideoScopeWaveformMode.Luma,
        string.Equals(settings.ScopeLumaScale, "Ire", StringComparison.OrdinalIgnoreCase));
}
