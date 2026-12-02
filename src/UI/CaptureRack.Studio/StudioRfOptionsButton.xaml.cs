using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfOptionsButton : Button
{
    public StudioRfOptionsButton() => InitializeComponent();

    internal string Label { set => DecoderOptionsLabel.Text = value; }

    internal bool HasOverrides { set => DecoderOverrideDot.Opacity = value ? 1 : 0; }
}
