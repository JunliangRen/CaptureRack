using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfFilePicker : StackPanel
{
    public StudioRfFilePicker() => InitializeComponent();

    internal Button Open => RfOpenFile;

    internal void ShowCommand(bool opening, bool canOpen, Func<string, string> label)
    {
        RfOpenFileLabel.Text = label(opening ? "RfOpeningFile" : "RfOpenFile");
        RfOpenFileIcon.Visibility = opening ? Visibility.Collapsed : Visibility.Visible;
        RfOpenFileSpinner.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        RfOpenFileSpinner.IsActive = opening;
        RfOpenFile.IsEnabled = canOpen;
    }

    internal void ShowFile(string path)
    {
        PlaybackFilePath.Text = path;
        PlaybackFilePath.Visibility = Visibility.Visible;
    }
}
