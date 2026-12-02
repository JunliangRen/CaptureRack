using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfDecoderMenu : StackPanel
{
    public StudioRfDecoderMenu() => InitializeComponent();

    internal void ApplyLanguage(Func<string, string> text)
    {
        ThreadBudget.Header = text("RfPreviewThreads");
        Ac3Delay.Header = text("RfAc3Delay");
        FieldViewLabel.Text = text("RfFieldViewLabel");
        RegionLabel.Text = text("RfRegionLabel");
        AutomationProperties.SetName(FieldView, FieldViewLabel.Text);
        AutomationProperties.SetName(Region, RegionLabel.Text);
        FieldFrameItem.Content = text("RfFieldFrame");
        FieldSplitItem.Content = text("RfFieldSplit");
        FieldTopItem.Content = text("RfFieldTop");
        FieldBottomItem.Content = text("RfFieldBottom");
        RegionActiveItem.Content = text("RfRegionActive");
        RegionFullItem.Content = text("RfRegionFull");
    }

    internal CheckBox BetaMonitorAudioPart => BetaMonitorAudio;
    internal StackPanel FieldViewPanelPart => FieldViewPanel;
    internal ComboBox FieldViewPart => FieldView;
    internal StackPanel RegionPanelPart => RegionPanel;
    internal ComboBox RegionPart => Region;
    internal NumberBox ThreadBudgetPart => ThreadBudget;
    internal NumberBox Ac3DelayPart => Ac3Delay;
    internal CheckBox CvbsRestorePart => CvbsRestore;
}
