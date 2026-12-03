using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfPlaybackBar : UserControl
{
    public StudioRfPlaybackBar() => InitializeComponent();

    internal void ApplyLanguage(Func<string, string> label)
    {
        ToolTipService.SetToolTip(RfStepBack, label("RfStepPrevTooltip"));
        ToolTipService.SetToolTip(RfStepForward, label("RfStepNextTooltip"));
        ToolTipService.SetToolTip(RfFieldBusyRing, label("RfSearchingField"));
        ToolTipService.SetToolTip(RfFieldHoldButton, label("RfFieldHoldResetTooltip"));
        AutomationProperties.SetName(RfStepBack, label("RfStepPrevTooltip"));
        AutomationProperties.SetName(RfStepForward, label("RfStepNextTooltip"));
        AutomationProperties.SetName(RfFieldHoldButton, label("RfFieldHoldResetTooltip"));
    }

    internal void SetPlayback(bool playing, bool enabled, string label)
    {
        RfPlayPauseIcon.Glyph = playing ? "\uE769" : "\uE768";
        RfPlayPauseButton.IsEnabled = enabled;
        RfPlayPauseLabel.Text = label;
        AutomationProperties.SetName(RfPlayPauseButton, label);
    }

    internal void SetInspection(RfPlaybackControls state, string field)
    {
        RfStepBack.IsEnabled = RfStepForward.IsEnabled = state.StepEnabled;
        RfFieldBusyRing.IsActive = state.Inspecting;
        RfFieldBusyRing.Visibility = state.Inspecting ? Visibility.Visible : Visibility.Collapsed;
        RfFieldHoldButton.Visibility = state.ShowHold ? Visibility.Visible : Visibility.Collapsed;
        if (state.ShowHold) RfFieldHoldLabel.Text = field;
    }
}
