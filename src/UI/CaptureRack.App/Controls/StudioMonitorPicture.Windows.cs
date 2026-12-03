using CaptureRack.App.Controls;
using Microsoft.UI.Xaml;

namespace CaptureRack.Studio;

public sealed partial class StudioMonitorPicture
{
    private readonly ScalarTransition previewFullscreenFade = new() { Duration = TimeSpan.FromMilliseconds(60) };

    partial void ApplyFullscreenButtonTransition() =>
        PreviewFullscreenButton.OpacityTransition = StudioFeedback.AnimationsEnabled ? previewFullscreenFade : null;
}
