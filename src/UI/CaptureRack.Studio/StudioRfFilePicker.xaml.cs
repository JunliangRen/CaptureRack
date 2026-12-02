using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfFilePicker : StackPanel
{
    public StudioRfFilePicker() => InitializeComponent();

    internal Button Open => RfOpenFile;
    internal FontIcon Icon => RfOpenFileIcon;
    internal ProgressRing Busy => RfOpenFileSpinner;
    internal TextBlock Label => RfOpenFileLabel;
    internal TextBlock PathLabel => PlaybackFilePath;
}
