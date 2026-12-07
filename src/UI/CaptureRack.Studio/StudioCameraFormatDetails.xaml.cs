using CaptureRack.App.Controls;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace CaptureRack.Studio;

public sealed partial class StudioCameraFormatDetails : UserControl
{
    private bool detailsExpanded;
    private Func<string, string> localize = key => key;

    public StudioCameraFormatDetails() => InitializeComponent();

    internal CameraFormatText Descriptions { get; private set; } = new(key => key);

    internal void ApplyLanguage(Func<string, string> label)
    {
        localize = label;
        Descriptions = new(label);
        DetailsHeading.Text = label("DsFormatDetails");
        VideoStreamLabel.Text = label("DsVideoStream");
        AutomationProperties.SetName(VideoStreamPicker, label("DsVideoStream"));
        VideoFormatLabel.Text = label("DsVideoFormat");
        AutomationProperties.SetName(VideoFormatPicker, label("DsVideoFormat"));
        AudioLabel.Text = label("DsAudioFormat");
        AutomationProperties.SetName(AudioPicker, label("DsAudioFormat"));
        NegotiateButton.Content = label("DsNegotiate");
        SampleButton.Content = label("DsSample");
        AdvertisedHeading.Text = label("DsDriverReported");
        NegotiatedHeading.Text = label("DsNegotiated");
        SampleHeading.Text = label("DsSampleResult");
        CopyDiagnosticsLabel.Text = label("DsCopyDiagnostics");
        AutomationProperties.SetName(CopyDiagnosticsButton, label("DsCopyDiagnostics"));
    }

    internal void SetAvailability(bool device, bool hasFormat, bool canInspect, bool canCopy)
    {
        Visibility = device ? Visibility.Visible : Visibility.Collapsed;
        ResultPanel.Visibility = hasFormat ? Visibility.Visible : Visibility.Collapsed;
        NegotiateButton.IsEnabled = SampleButton.IsEnabled = canInspect;
        CopyDiagnosticsButton.IsEnabled = canCopy;
    }

    internal void ShowEvidence(string advertised, string? negotiated, string? sample, CameraEvidenceView view = CameraEvidenceView.Manual)
    {
        AdvertisedText.Text = advertised;
        NegotiatedText.Text = negotiated ?? localize(view switch
        {
            CameraEvidenceView.LivePreview => "CameraWaitingFormat",
            CameraEvidenceView.StoppedPreview => "CameraNoNegotiatedFormat",
            _ => "DsNotTested"
        });
        SampleText.Text = sample ?? localize(view switch
        {
            CameraEvidenceView.LivePreview => "CameraWaitingSample",
            CameraEvidenceView.StoppedPreview => "CameraNoSample",
            _ => "DsNotTested"
        });
    }

    internal void CopyReport(string json)
    {
        var data = new DataPackage();
        data.SetText(json);
        Clipboard.SetContent(data);
        StudioFeedback.FlashCopied(CopyDiagnosticsIcon, "\uE8C8", CopyDiagnosticsLabel,
            localize("CopiedFeedback"), () => localize("DsCopyDiagnostics"), this);
    }

    private void DetailsToggle_Click(object sender, RoutedEventArgs e)
    {
        detailsExpanded = !detailsExpanded;
        DetailsBody.Visibility = detailsExpanded ? Visibility.Visible : Visibility.Collapsed;
        StudioFeedback.AnimateChevron(DetailsChevron, detailsExpanded);
    }
}
