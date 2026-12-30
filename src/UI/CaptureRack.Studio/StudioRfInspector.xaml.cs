using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfInspector : UserControl
{
    public StudioRfInspector()
    {
        InitializeComponent();
        SourceCard.DeviceBox.SelectionChanged += (_, _) => SourceCard.UpdateCopyCommand(Telemetry.Reading);
        SourceCard.CopyDiagnosticsButton.Click += (_, _) => SourceCard.CopyDiagnostics(Telemetry.Reading);
    }

    internal void ShowDiscovery(IEnumerable<Func<string>> messages)
    {
        SourceCard.ShowDiagnostics(messages);
        SourceCard.UpdateCopyCommand(Telemetry.Reading);
    }

    internal void SetTelemetry(string text, double? percent = null)
    {
        Telemetry.SetTelemetry(text, percent);
        SourceCard.UpdateCopyCommand(Telemetry.Reading);
    }

    internal void ShowSource(RfInspectorPresentation view)
    {
        SourceCard.PlaybackFilePanel.Visibility = Visible(view.FilePicker);
        SourceCard.FileRatePanel.Visibility = Visible(view.FileRate);
        CaptureTuningCard.Visibility = Visible(view.CaptureTuning);
        CaptureTuningCard.ShowSource(view.Source);
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
