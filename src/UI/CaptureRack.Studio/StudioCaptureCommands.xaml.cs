using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.Studio;

public sealed partial class StudioCaptureCommands : StackPanel
{
    public StudioCaptureCommands()
    {
        InitializeComponent();
        StartButton.Click += (_, _) => TryInvoke(StudioShortcut.Preview);
        RecordButton.Click += (_, _) => TryInvoke(StudioShortcut.Record);
    }

    internal event Action? PreviewRequested;
    internal event Action? RecordRequested;

    internal bool TryInvoke(StudioShortcut command) =>
        Transport.TryInvoke(command, PreviewRequested, RecordRequested);

    internal void BindFullscreen(StudioFullscreenCommands commands) =>
        commands.RecordButton.Click += (_, _) => TryInvoke(StudioShortcut.Record);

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

    internal WorkspaceTransport Transport { get; private set; }

    internal void ApplyTransport(WorkspaceTransport state)
    {
        Transport = state;
        Visibility = state.ShowPreview || state.ShowRecording ? Visibility.Visible : Visibility.Collapsed;
        StartButtonHost.Visibility = StartButton.Visibility = state.ShowPreview ? Visibility.Visible : Visibility.Collapsed;
        RecordButtonHost.Visibility = RecordButton.Visibility = state.ShowRecording ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = state.PreviewEnabled;
        RecordButton.IsEnabled = state.RecordEnabled;
        SetHint(StartButtonHost, state.PreviewHint);
        SetHint(RecordButtonHost, state.RecordHint);
    }

    // Disabled buttons do not receive pointer events. Their transparent hosts do.
    internal static void SetHint(FrameworkElement host, string? text)
    {
        if (!Equals(ToolTipService.GetToolTip(host), text))
            ToolTipService.SetToolTip(host, text);
    }

    internal Button StartButtonPart => StartButton;
    internal TextBlock PreviewActionLabelPart => PreviewActionLabel;
    internal Button RecordButtonPart => RecordButton;
    internal TextBlock RecordActionLabelPart => RecordActionLabel;
}
