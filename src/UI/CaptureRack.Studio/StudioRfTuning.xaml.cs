using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

internal enum RfTuningEdit { Format, Rate, Switches, Ramp, Rtl, Vga }

public sealed partial class StudioRfTuning : UserControl
{
    internal event Action<RfTuningEdit>? Edited;

    public StudioRfTuning()
    {
        InitializeComponent();
        Format.SelectionChanged += (_, _) => Edited?.Invoke(RfTuningEdit.Format);
        DddRate.SelectionChanged += (_, _) => Edited?.Invoke(RfTuningEdit.Rate);
        Sw401.SelectionChanged += (_, _) => Edited?.Invoke(RfTuningEdit.Switches);
        TestRamp.Checked += (_, _) => Edited?.Invoke(RfTuningEdit.Ramp);
        TestRamp.Unchecked += (_, _) => Edited?.Invoke(RfTuningEdit.Ramp);
        foreach (var menu in new[] { RtlMode, FrequencyPreset, RatePreset })
            menu.SelectionChanged += (_, _) => Edited?.Invoke(RfTuningEdit.Rtl);
        Frequency.ValueChanged += (_, _) => Edited?.Invoke(RfTuningEdit.Rtl);
        CustomRate.ValueChanged += (_, _) => Edited?.Invoke(RfTuningEdit.Rtl);
        VgaControl.Slider.ValueChanged += (_, _) => Edited?.Invoke(RfTuningEdit.Vga);
    }

    internal bool HasOpenDropdown => Format.IsDropDownOpen || DddRate.IsDropDownOpen || Sw401.IsDropDownOpen ||
        RtlMode.IsDropDownOpen || FrequencyPreset.IsDropDownOpen || RatePreset.IsDropDownOpen;

    internal void ShowSource(RfSourceKind source)
    {
        bool domesday = source == RfSourceKind.Domesday;
        DddOptions.Visibility = LdfFormat.Visibility = domesday ? Visibility.Visible : Visibility.Collapsed;
        LdfFormat.IsEnabled = domesday;
        RtlOptions.Visibility = source == RfSourceKind.Rtl ? Visibility.Visible : Visibility.Collapsed;
        FormatPanel.Visibility = source == RfSourceKind.File ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetEditing(bool edit, bool vga)
    {
        Format.IsEnabled = edit && FormatPanel.Visibility == Visibility.Visible;
        Sw401.IsEnabled = TestRamp.IsEnabled = DddRate.IsEnabled = edit;
        RtlMode.IsEnabled = FrequencyPreset.IsEnabled = RatePreset.IsEnabled = Frequency.IsEnabled = CustomRate.IsEnabled = edit;
        // Live gain adjustment does not reopen or retune the receiver.
        VgaControl.Slider.IsEnabled = vga;
    }

    internal void ShowRtlFields(Func<string, string> labels)
    {
        Frequency.Visibility = FrequencyPreset.SelectedItem is RtlPreset { Hertz: 0 } ? Visibility.Visible : Visibility.Collapsed;
        CustomRate.Visibility = RatePreset.SelectedItem is RtlPreset { Hertz: 0 } ? Visibility.Visible : Visibility.Collapsed;
        string? error = Selection.RtlError;
        RtlSettingHint.Text = error == null ? "" : labels(error);
        RtlErrorBanner.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ApplyLanguage(Func<string, string> labels)
    {
        CaptureSectionHeading.Text = labels("RfCaptureHeading");
        FormatLabel.Text = labels("RfFormatLabel");
        DddRateLabel.Text = labels("RfDddRateLabel");
        Sw401Label.Text = labels("RfSwitchHeader");
        RtlModeLabel.Text = labels("RfRtlModeLabel");
        FrequencyLabel.Text = labels("RfFrequency");
        RateLabel.Text = labels("RfMetricSampleRate");
        VgaControl.ApplyLanguage(labels);
        LdfFormat.Content = labels("RfLdfFormat");
        TestRamp.Content = labels("RfTestRamp");
        GainText.Text = labels("RfManualGain");
        AutomationProperties.SetName(Format, labels("RfFormatLabel"));
        AutomationProperties.SetName(DddRate, labels("RfDddRateLabel"));
        AutomationProperties.SetName(Sw401, labels("RfSwitchHeader"));
        AutomationProperties.SetName(RtlMode, labels("RfRtlModeLabel"));
        AutomationProperties.SetName(FrequencyPreset, labels("RfFrequency"));
        AutomationProperties.SetName(RatePreset, labels("RfMetricSampleRate"));
    }
}
