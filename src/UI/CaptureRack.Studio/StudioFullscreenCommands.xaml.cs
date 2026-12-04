using CaptureRack.App;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.Studio;

public sealed partial class StudioFullscreenCommands : UserControl
{
    private readonly SolidColorBrush WhiteSpinnerBrush = new(Microsoft.UI.Colors.White);
    private string? lastSignalDotBrushKey;
    public StudioFullscreenCommands() => InitializeComponent();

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

    internal Func<bool>? CanSwitchDisplay { get; set; }

    public void UpdateChrome(
        string statusText,
        string signalDotBrushKey,
        bool recordingActive,
        bool finalizing,
        string clockText,
        bool showClock,
        bool showRecordButton,
        bool recordEnabled,
        string recordLabel,
        Style recordStyle,
        string exitLabel,
        bool showAudioMute = false,
        bool audioMonitorActive = false,
        string audioMuteTooltip = "",
        string? audioRouteBadge = null,
        bool showPlaybackButton = false,
        bool playbackPlaying = false,
        bool playbackEnabled = false,
        string playbackLabel = "",
        bool showFieldStep = false,
        bool fieldStepEnabled = false,
        string stepBackTooltip = "",
        string stepForwardTooltip = "",
        bool showSwitchDisplay = false,
        string switchDisplayTooltip = "")
    {
        ShowSignal(statusText, signalDotBrushKey);
        UpdateClockText(clockText);
        ClockText.Visibility = showClock ? Visibility.Visible : Visibility.Collapsed;

        PlaybackButtonHost.Visibility = PlaybackButton.Visibility = showPlaybackButton ? Visibility.Visible : Visibility.Collapsed;
        PlaybackButton.IsEnabled = playbackEnabled;
        PlaybackIcon.Glyph = playbackPlaying ? "\uE769" : "\uE768";
        if (PlaybackLabel.Text != playbackLabel)
            PlaybackLabel.Text = playbackLabel;
        AutomationProperties.SetName(PlaybackButton, playbackLabel);

        StepBackButton.Visibility = StepForwardButton.Visibility = showFieldStep ? Visibility.Visible : Visibility.Collapsed;
        StepBackButton.IsEnabled = StepForwardButton.IsEnabled = fieldStepEnabled;
        if (showFieldStep)
        {
            if (!string.IsNullOrEmpty(stepBackTooltip))
            {
                ToolTipService.SetToolTip(StepBackButton, stepBackTooltip);
                AutomationProperties.SetName(StepBackButton, stepBackTooltip);
            }
            if (!string.IsNullOrEmpty(stepForwardTooltip))
            {
                ToolTipService.SetToolTip(StepForwardButton, stepForwardTooltip);
                AutomationProperties.SetName(StepForwardButton, stepForwardTooltip);
            }
        }

        AudioMuteButton.Visibility = showAudioMute ? Visibility.Visible : Visibility.Collapsed;
        AudioMuteIcon.Glyph = audioMonitorActive ? "\uE767" : "\uE74F";
        AudioMuteIcon.Foreground = StudioBrushes.Resolve(this,
            audioMonitorActive ? "StudioAccentBrush" : "StudioTextSecondaryBrush");
        AudioMuteButton.Background = audioMonitorActive
            ? StudioBrushes.Resolve(this, "StudioAccentSoftBrush")
            : StudioBrushes.Transparent;
        if (!string.IsNullOrEmpty(audioMuteTooltip))
        {
            ToolTipService.SetToolTip(AudioMuteButton, audioMuteTooltip);
            AutomationProperties.SetName(AudioMuteButton, audioMuteTooltip);
        }
        var hasRoute = !string.IsNullOrEmpty(audioRouteBadge);
        AudioRouteText.Visibility = hasRoute ? Visibility.Visible : Visibility.Collapsed;
        if (hasRoute && AudioRouteText.Text != audioRouteBadge)
            AudioRouteText.Text = audioRouteBadge;

        RecordButtonHost.Visibility = RecordButton.Visibility = showRecordButton ? Visibility.Visible : Visibility.Collapsed;
        RecordButton.IsEnabled = recordEnabled;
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
