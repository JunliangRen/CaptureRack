using CaptureRack.Core.Settings;
using CaptureRack.DeckLink;

namespace CaptureRack.Monitoring.Video;

public readonly record struct StudioPreviewDisplay(PreviewDeinterlaceMode Deinterlace, PreviewAspectMode Aspect, PreviewColorMatrix Matrix)
{
    public static StudioPreviewDisplay From(DesktopPreferences settings) => new(
        Parse(settings.PreviewDeinterlace, PreviewDeinterlaceMode.BobWeave),
        Parse(settings.PreviewAspectRatio, PreviewAspectMode.Auto),
        Parse(settings.PreviewColorMatrix, PreviewColorMatrix.Auto));

    private static T Parse<T>(string tag, T fallback) where T : struct, Enum =>
        Enum.TryParse<T>(tag, true, out var value) && Enum.IsDefined(value) ? value : fallback;
}
