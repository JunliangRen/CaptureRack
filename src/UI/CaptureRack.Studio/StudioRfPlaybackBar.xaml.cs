using System.Globalization;
using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfPlaybackBar : UserControl
{
    public StudioRfPlaybackBar()
    {
        InitializeComponent();
        Playback = BindButtons(RfPlayPauseButton, RfStepBack, RfStepForward);
        RfFieldHoldButton.Click += (_, _) => RestoreViewRequested?.Invoke();
        sampleTip.Opened += (_, _) => RefreshSampleTip();
        Timeline.CursorChanged += (sample, seconds) =>
        {
            var text = SetClock(clockFile, sample, seconds);
            SeekPreviewed?.Invoke(sample, text);
        };
    }

    internal RfPlaybackCommands Playback { get; }
    internal event Action? RestoreViewRequested;
    internal event Action<long, string>? SeekPreviewed;

    internal static RfPlaybackCommands BindButtons(Button toggle, Button previous, Button next)
    {
        // A collapsed transport can still supply commands to its active fullscreen mirror.
        static bool Available(Button button) => button is { Visibility: Visibility.Visible, IsEnabled: true };
        var playback = new RfPlaybackCommands(() => Available(toggle), () => Available(previous), () => Available(next));
        toggle.Click += (_, _) => playback.TryInvoke(StudioShortcut.PlayPause);
        previous.Click += (_, _) => playback.TryInvoke(StudioShortcut.PreviousField);
        next.Click += (_, _) => playback.TryInvoke(StudioShortcut.NextField);
        return playback;
    }

    private readonly ToolTip sampleTip = new();
    private RfPlaybackFile? clockFile;
    private long clockSample;
    private Func<string, string>? labels;
    private CultureInfo numberCulture = CultureInfo.CurrentCulture;

    internal void ApplyLanguage(Func<string, string> label, CultureInfo culture)
    {
        labels = label;
        numberCulture = culture;
        RefreshSampleTip();
        ToolTipService.SetToolTip(RfStepBack, label("RfStepPrevTooltip"));
        ToolTipService.SetToolTip(RfStepForward, label("RfStepNextTooltip"));
        ToolTipService.SetToolTip(RfFieldBusyRing, label("RfSearchingField"));
        ToolTipService.SetToolTip(RfFieldHoldButton, label("RfFieldHoldResetTooltip"));
        AutomationProperties.SetName(RfStepBack, label("RfStepPrevTooltip"));
        AutomationProperties.SetName(RfStepForward, label("RfStepNextTooltip"));
        AutomationProperties.SetName(RfFieldHoldButton, label("RfFieldHoldResetTooltip"));
    }

    private void RefreshSampleTip()
    {
        if (clockFile != null && labels != null)
            sampleTip.Content = clockFile.FormatSampleRange(clockSample, labels, numberCulture);
    }

    internal string ShowPosition(RfPlaybackFile? file, long sample, bool force)
    {
        Timeline.ShowPosition(file, sample, force);
        return SetClock(file, sample, Timeline.Seek.Value);
    }

    private string SetClock(RfPlaybackFile? file, long sample, double positionSeconds)
    {
        // The display clock rounds to tenths. Keep the source cursor exact even within one tick.
        bool changedFile = !ReferenceEquals(clockFile, file);
        if (changedFile || clockSample != sample)
        {
            clockFile = file;
            clockSample = sample;
            if (changedFile || sampleTip.IsOpen) RefreshSampleTip();
            if (changedFile) ToolTipService.SetToolTip(RfPlaybackTime, file == null ? null : sampleTip);
        }
        var text = RfPlaybackFile.FormatPlaybackRange(positionSeconds, file?.DurationSeconds);
        if (RfPlaybackTime.Text != text) RfPlaybackTime.Text = text;
        return text;
    }

    internal void SetControls(RfPlaybackControls state, bool playEnabled, bool seekEnabled,
        bool topField, Func<string, string> label)
    {
        string action = label(state.ActionLabel);
        RfPlayPauseIcon.Glyph = state.Playing ? "\uE769" : "\uE768";
        Timeline.Seek.IsEnabled = seekEnabled;
        RfPlayPauseButton.IsEnabled = playEnabled;
        RfPlayPauseLabel.Text = action;
        AutomationProperties.SetName(RfPlayPauseButton, action);
        RfStepBack.IsEnabled = RfStepForward.IsEnabled = state.StepEnabled;
        RfFieldBusyRing.IsActive = state.Inspecting;
        RfFieldBusyRing.Visibility = state.Inspecting ? Visibility.Visible : Visibility.Collapsed;
        RfFieldHoldButton.IsEnabled = state.ShowHold;
        RfFieldHoldButton.Visibility = state.ShowHold ? Visibility.Visible : Visibility.Collapsed;
        if (state.ShowHold) RfFieldHoldLabel.Text = label(topField ? "RfFieldTop" : "RfFieldBottom");
    }
}
