using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.Studio;

public sealed partial class StudioHeader : Grid
{
    public StudioHeader() => InitializeComponent();

    internal event Action<string>? SourceSelected;

    private void SelectSource(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string source })
        {
            SourceRackFlyout.Hide();
            SourceSelected?.Invoke(source);
        }
    }
}

internal sealed record SourceRackRow(
        string BackendId,
        string IconGlyph,
        string Name,
        string Subtitle,
        string BadgeText,
        Visibility BadgeVisibility,
        Brush BadgeBackground,
        Brush BadgeForeground,
        bool IsSelectable,
        Brush CardBackground,
        Brush CardBorder,
        Brush IconForeground);
