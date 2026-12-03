using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfTimeline : StackPanel
{
    public StudioRfTimeline() => InitializeComponent();

    public Microsoft.UI.Xaml.UIElement? Detail
    {
        get => DetailSlot.Content as Microsoft.UI.Xaml.UIElement;
        set => DetailSlot.Content = value;
    }

    internal Slider Seek => RfSeek;
    internal TextBlock FileName => RfPlaybackName;
}
