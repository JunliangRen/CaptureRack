using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfTuning : UserControl
{
    public StudioRfTuning() => InitializeComponent();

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
