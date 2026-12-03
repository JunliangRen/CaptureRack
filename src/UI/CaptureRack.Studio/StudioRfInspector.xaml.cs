using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfInspector : UserControl
{
    public StudioRfInspector() => InitializeComponent();

    internal void ShowSource(RfInspectorPresentation view)
    {
        SourceCard.PlaybackFilePanel.Visibility = Visible(view.FilePicker);
        SourceCard.FileRatePanel.Visibility = Visible(view.FileRate);
        CaptureTuningCard.Visibility = Visible(view.CaptureTuning);
        CaptureTuningCard.RtlOptions.Visibility = Visible(view.Source == RfSourceKind.Rtl);
        CaptureTuningCard.DddOptions.Visibility = Visible(view.Source == RfSourceKind.Domesday);
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
