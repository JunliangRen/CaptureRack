using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfTimeline : StackPanel
{
    public StudioRfTimeline() => InitializeComponent();

    internal Slider Seek => RfSeek;
    internal TextBlock FileName => RfPlaybackName;
}
