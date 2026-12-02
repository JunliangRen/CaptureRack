using CaptureRack.App;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.Studio;

public sealed partial class StudioCaptureCommands : StackPanel
{
    public StudioCaptureCommands() => InitializeComponent();

    internal void ShowActions(string previewLabel, string recordLabel, bool previewing, bool recording,
        bool finalizing = false, bool playback = false)
    {
        PreviewActionLabel.Text = previewLabel;
        RecordActionLabel.Text = recordLabel;
        PreviewActionIcon.Glyph = previewing ? playback ? "\uE769" : "\uE71A" : "\uE768";
        RecordActionDot.Visibility = recording || finalizing ? Visibility.Collapsed : Visibility.Visible;
        RecordActionStopIcon.Visibility = recording && !finalizing ? Visibility.Visible : Visibility.Collapsed;
        RecordActionSpinner.Visibility = finalizing ? Visibility.Visible : Visibility.Collapsed;
        RecordActionSpinner.IsActive = finalizing;
        if (finalizing)
            RecordActionSpinner.Foreground = recording ? new SolidColorBrush(Microsoft.UI.Colors.White) : StudioBrushes.Resolve(this, "StudioRecBrush");
        RecordButton.Style = (Style)Application.Current.Resources[recording ? "StudioRecordActiveButtonStyle" : "StudioRecordIdleButtonStyle"];
        AutomationProperties.SetName(StartButton, previewLabel);
        AutomationProperties.SetName(RecordButton, recordLabel);
    }

    internal Border StartButtonHostPart => StartButtonHost;
    internal Button StartButtonPart => StartButton;
    internal TextBlock PreviewActionLabelPart => PreviewActionLabel;
    internal Border RecordButtonHostPart => RecordButtonHost;
    internal Button RecordButtonPart => RecordButton;
    internal TextBlock RecordActionLabelPart => RecordActionLabel;
}
