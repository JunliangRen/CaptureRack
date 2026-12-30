using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.Studio;

public sealed partial class StudioFullscreenCommands : UserControl
{
    private readonly SolidColorBrush WhiteSpinnerBrush = new(Microsoft.UI.Colors.White);
    private string? lastSignalDotBrushKey;
    internal RfPlaybackCommands Playback { get; }

    public StudioFullscreenCommands()
    {
        InitializeComponent();
        Playback = StudioRfPlaybackBar.BindButtons(PlaybackButton, StepBackButton, StepForwardButton);
    }

    public void UpdateClockText(string clockText)
    {
        if (ClockText.Text != clockText)
            ClockText.Text = clockText;
    }

    internal void ShowSignal(string statusText, string signalDotBrushKey)
    {
        if (StatusText.Text != statusText)
            StatusText.Text = statusText;
        if (lastSignalDotBrushKey != signalDotBrushKey)
        {
            lastSignalDotBrushKey = signalDotBrushKey;
            SignalDot.Fill = StudioBrushes.Resolve(this, signalDotBrushKey);
        }
    }

    private static void MirrorFieldButton(Button source, Button destination)
    {
        destination.IsEnabled = source.IsEnabled;
        var label = AutomationProperties.GetName(source);
        ToolTipService.SetToolTip(destination, label);
        AutomationProperties.SetName(destination, label);
    }

    internal Func<bool>? CanSwitchDisplay { get; set; }

    public void UpdateChrome(
        string statusText,
        string signalDotBrushKey,
        bool recordingActive,
        bool finalizing,
        string clockText,
        bool showClock,
        StudioCaptureCommands capture,
        string exitLabel,
        FullscreenSpeaker speaker,
        StudioRfPlaybackBar? playback = null,
        bool showFieldStep = false,
        bool showSwitchDisplay = false,
        string switchDisplayTooltip = "")
    {
        ShowSignal(statusText, signalDotBrushKey);
        UpdateClockText(clockText);
        ClockText.Visibility = showClock ? Visibility.Visible : Visibility.Collapsed;

        PlaybackButtonHost.Visibility = PlaybackButton.Visibility = playback != null ? Visibility.Visible : Visibility.Collapsed;
        StepBackButton.Visibility = StepForwardButton.Visibility = showFieldStep && playback != null ? Visibility.Visible : Visibility.Collapsed;
        if (playback != null)
        {
            PlaybackButton.IsEnabled = playback.RfPlayPauseButton.IsEnabled;
            PlaybackIcon.Glyph = playback.RfPlayPauseIcon.Glyph;
            var action = playback.RfPlayPauseLabel.Text;
            if (PlaybackLabel.Text != action) PlaybackLabel.Text = action;
            AutomationProperties.SetName(PlaybackButton, action);
            if (showFieldStep)
            {
                MirrorFieldButton(playback.RfStepBack, StepBackButton);
                MirrorFieldButton(playback.RfStepForward, StepForwardButton);
            }
        }

        AudioMuteButton.Visibility = speaker.Visible ? Visibility.Visible : Visibility.Collapsed;
        AudioMuteIcon.Glyph = speaker.Active ? "\uE767" : "\uE74F";
        AudioMuteIcon.Foreground = StudioBrushes.Resolve(this,
            speaker.Active ? "StudioAccentBrush" : "StudioTextSecondaryBrush");
        AudioMuteButton.Background = speaker.Active
            ? StudioBrushes.Resolve(this, "StudioAccentSoftBrush")
            : StudioBrushes.Transparent;
        ToolTipService.SetToolTip(AudioMuteButton, speaker.Tooltip);
        AutomationProperties.SetName(AudioMuteButton, speaker.Tooltip);
        AudioRouteText.Visibility = speaker.RouteBadge != null ? Visibility.Visible : Visibility.Collapsed;
        if (speaker.RouteBadge is { } badge && AudioRouteText.Text != badge)
            AudioRouteText.Text = badge;

        var transport = capture.Transport;
        StudioCaptureCommands.SetHint(PlaybackButtonHost, transport.PreviewHint);
        StudioCaptureCommands.SetHint(RecordButtonHost, transport.RecordHint);
        RecordButtonHost.Visibility = RecordButton.Visibility = transport.ShowRecording ? Visibility.Visible : Visibility.Collapsed;
        RecordButton.IsEnabled = transport.RecordEnabled;
        var recordStyle = capture.RecordButtonPart.Style;
        var recordLabel = capture.RecordActionLabelPart.Text;
        if (!ReferenceEquals(RecordButton.Style, recordStyle))
            RecordButton.Style = recordStyle;
        if (RecordLabel.Text != recordLabel)
            RecordLabel.Text = recordLabel;
        AutomationProperties.SetName(RecordButton, recordLabel);
        RecordIcon.Glyph = recordingActive ? "\uE71A" : "\uE7C8";
        RecordIcon.Visibility = finalizing ? Visibility.Collapsed : Visibility.Visible;
        RecordSpinner.Visibility = finalizing ? Visibility.Visible : Visibility.Collapsed;
        RecordSpinner.IsActive = finalizing;
        if (finalizing)
        {
            RecordSpinner.Foreground = recordingActive
                ? WhiteSpinnerBrush
                : StudioBrushes.Resolve(this, "StudioRecBrush");
        }

        showSwitchDisplay |= CanSwitchDisplay?.Invoke() == true;
        SwitchDisplayButton.Visibility = showSwitchDisplay ? Visibility.Visible : Visibility.Collapsed;
        if (showSwitchDisplay && !string.IsNullOrEmpty(switchDisplayTooltip))
        {
            ToolTipService.SetToolTip(SwitchDisplayButton, switchDisplayTooltip);
            AutomationProperties.SetName(SwitchDisplayButton, switchDisplayTooltip);
        }

        if (ExitLabel.Text != exitLabel)
            ExitLabel.Text = exitLabel;
        AutomationProperties.SetName(ExitButton, exitLabel);
    }

}
