using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioFullscreenBar : Grid
{
    private StudioFullscreenBehavior? behavior;
    public StudioFullscreenBar() => InitializeComponent();

    internal void Attach(FrameworkElement root, Action<bool>? transition = null)
    {
        behavior = new(root, Surface, visible =>
        {
            if (transition == null) Opacity = visible ? 1 : 0;
            else transition(visible);
            IsHitTestVisible = visible;
        });
    }

    internal void SetActive(bool active)
    {
        Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        behavior?.SetActive(active);
    }
}
