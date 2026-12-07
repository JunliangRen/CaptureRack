using CaptureRack.App.Controls;
using CaptureRack.Core;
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

    internal void ApplyLanguage(Func<string, string> label)
    {
        localize = label;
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

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(video))]
    internal static string? JoinStreams(string? video, string? audio) =>
        video == null ? audio : audio == null ? video : video + "\n" + audio;

    internal string DescribeVideoSample(int bytes, string scanKey, bool? complete) =>
        $"{bytes:N0} B · {localize(scanKey)}" + (complete == true ? "" : " · " + localize(complete == false ? "CameraInvalidVideoSample" : "CameraUnknownVideoSample"));

    internal string DescribeInspection(long videoPackets, long? audioPackets, int? drops,
        CapturePacketInfo? video, string scan, bool? complete,
        CapturePacketInfo? audio, int? audioFrames,
        VideoSequenceStats? sequence = null, long? outputDrops = null)
    {
        var rows = new List<string> { string.Format(localize("CameraPacketCount"), localize("DsVideo"), videoPackets) };
        if (audioPackets.HasValue) rows.Add(string.Format(localize("CameraPacketCount"), localize("DsAudio"), audioPackets));
        rows.Add(string.Format(localize("DsDriverDrops"), drops?.ToString("N0") ?? localize("CameraNotReported")));
        if (sequence is { } numbers)
            rows.Add($"{localize("CameraSequenceGaps")} · {numbers.MissingFrames?.ToString("N0") ?? localize("CameraNotReported")}");
        if (outputDrops.HasValue)
            rows.Add($"{localize("CameraVideoOutputDrops")} · {outputDrops.Value:N0}");
        if (video != null)
            rows.Add(FirstPacket("DsVideo", DescribeVideoSample(video.Bytes, scan, complete), video));
        if (audio != null)
        {
            var detail = $"{audio.Bytes:N0} B";
            if (audioFrames.HasValue) detail += " · " + string.Format(localize("CameraPcmFrames"), audioFrames);
            rows.Add(FirstPacket("DsAudio", detail, audio));
        }
        return string.Join("\n", rows);
    }

    private string FirstPacket(string stream, string detail, CapturePacketInfo packet)
    {
        static string Time(TimeSpan? time) => time?.TotalMilliseconds.ToString("0.####") ?? "—";
        return string.Format(localize("CameraFirstPacket"), localize(stream), detail, Time(packet.Start), Time(packet.End));
    }

    internal string DescribeAudioSample(int bytes) => $"{localize("DsAudio")} · {bytes:N0} B";

    internal string DescribeAudio(string codec, int? rate, int? channels, int? bits) =>
        string.Format(localize("DsAudioDescription"), codec, rate, channels, bits);

    internal string DescribeVideo(string encoding, int? width, int? height, double? fps, string scanKey) =>
        width == null ? encoding : $"{encoding} · {width} × {height} · {fps:0.###} fps · {localize(scanKey)}";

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
