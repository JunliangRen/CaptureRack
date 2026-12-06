using System.Globalization;
using CaptureRack.Monitoring.Session;
using CaptureRack.Recording;
using CaptureRack.Studio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace
{
    private bool encodingControlsReady;
    private bool updatingEncoding;
    private RecordingAudioCodec preferredAudio = RecordingAudioCodec.Pcm;
    private int SourceChannels => (camera as IStudioCameraInput)?.RecordingAudioChannels ?? (TestInspector.SelectedScenario == CaptureRack.DeckLink.TestSignalScenario.MultiChannel ? 8 : 2);
    private int SourceRate => (camera as IStudioCameraInput)?.RecordingAudioRate ?? 48000;

    private void Encoding_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!encodingControlsReady || updatingEncoding) return;
        if (sender == VideoCodec) VideoLevel.Text = "";
        if (sender == AudioCodec && AudioCodec.SelectedItem is ComboBoxItem audio)
            preferredAudio = Enum.Parse<RecordingAudioCodec>((string)audio.Tag);
        UpdateCommands();
    }

    private void Deinterlace_Changed(object sender, RoutedEventArgs e) => UpdateCommands();

    private RecordingOutput VideoOutput => VideoCodec.SelectedItem is ComboBoxItem item
        ? Enum.Parse<RecordingOutput>((string)item.Tag) : RecordingOutput.Ffv1;

    private (RecordingEncoding Encoding, bool BitrateValid) SelectedEncoding() => (FireWireSelected ? 0 : RecordingFormat.SelectedIndex) switch
    {
        1 => RecordingEncodingRules.ReadSelection(VideoOutput, preferredAudio, SourceChannels, SourceRate,
            VideoBitrate.Text, VideoLevel.Text, Deinterlace.IsChecked == true),
        _ => (new RecordingEncoding(), true)
    };

    internal void ApplyRecordingLanguage()
    {
        OutputCard.RecordingLabelHeading.Text = StudioLabels.Get("RecordingLabelHeading");
        OutputCard.RecordingLabelBox.PlaceholderText = StudioLabels.Get("RecordingLabelPlaceholder");
        OutputCard.OutputHeading.Text = StudioLabels.Get("Output");
        OutputCard.OutputHelpText.Text = StudioLabels.Get("OutputHelp");
        OutputCard.BrowseLabel.Text = StudioLabels.Get("Browse");
        updatingEncoding = true;
        try { OutputCard.ApplyEncodingLanguage(StudioLabels.Get); }
        finally { updatingEncoding = false; }
        UpdateCommands();
    }

    private readonly RecordingFolderProbe<(ulong AvailableBytes, ulong TotalBytes)> space = new(RecordingFolderSpace.QueryVolume);
    private readonly DispatcherTimer spaceTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private string? capacityFolder;
    private string? measuredFolder;
    private (ulong AvailableBytes, ulong TotalBytes)? volume;

    private void RestoreEncoding()
    {
        var encoding = SpeakerPreferences.CustomEncoding;
        RecordingFormat.SelectedIndex = SpeakerPreferences.SoftwareEncoding ? 1 : 0;
        VideoCodec.SelectedItem = VideoCodec.Items.Cast<ComboBoxItem>().First(item => Equals(item.Tag, encoding.Output.ToString()));
        preferredAudio = encoding.AudioCodec is { } audio && Enum.IsDefined(audio) ? audio : RecordingAudioCodec.Pcm;
        VideoBitrate.Text = encoding.VideoKbps?.ToString(CultureInfo.InvariantCulture) ?? "";
        VideoLevel.Text = encoding.Level ?? "";
        Deinterlace.IsChecked = encoding.Deinterlace;
    }

    private void RememberEncoding()
    {
        if (updatingEncoding || !encodingControlsReady || closed) return;
        var (valid, rate) = RecordingEncodingRules.ValidateBitrateText(VideoBitrate.Text);
        if (!valid) return;
        var encoding = new RecordingEncoding(VideoOutput, rate, VideoLevel.Text.Trim(), Deinterlace.IsChecked == true, preferredAudio);
        SpeakerPreferences = SpeakerPreferences with { SoftwareEncoding = RecordingFormat.SelectedIndex == 1, CustomEncoding = encoding };
    }

    private void RefreshCapacity(bool query = false)
    {
        var folder = OutputDirectory.Text.Trim();
        if (folder != capacityFolder)
        {
            capacityFolder = folder;
            measuredFolder = null;
            volume = null;
            query = true;
        }
        if (!presented || closed)
        {
            space.Clear();
            return;
        }
        if (!Path.IsPathFullyQualified(folder))
        {
            space.Clear();
            measuredFolder = folder;
        }
        else if (query)
        {
            _ = space.RefreshAsync(folder, (path, result) =>
            {
                measuredFolder = path;
                volume = result;
                RefreshCapacity();
            });
        }
        RecordingCapacity? capacity = volume is { } current ? EstimateCapacity(current.AvailableBytes) : null;
        OutputCard.ShowStorage(StatusFooter, folder, measuredFolder, capacity, volume?.TotalBytes ?? 0, StudioLabels.Get, StudioLabels.Culture);
    }

    private RecordingCapacity EstimateCapacity(ulong available)
    {
        var (encoding, valid) = SelectedEncoding();
        if (!sourceAvailable) return RecordingCapacity.FreeSpaceOnly(available);
        return camera switch
        {
            null => TestSignalRecording.EstimateCapacity(available, encoding, valid, SourceChannels),
            IStudioCameraInput input when encoding.IsSoftware => RecordingCapacity.ForSoftware(available, valid ? input.EstimateSoftwareRate(encoding) : null),
            DeckLinkMonitorInput input => input.NativeCapacity(available),
            _ => RecordingCapacity.FreeSpaceOnly(available)
        };
    }

    private bool UpdateEncodingControls()
    {
        bool available = !FireWireSelected && sourceAvailable;
        var output = available && RecordingFormat.SelectedIndex == 1 ? VideoOutput : RecordingOutput.Native;
        updatingEncoding = true;
        try
        {
            return OutputCard.ShowEncoding(available, new(output, preferredAudio, SourceChannels, SourceRate),
                camera?.HasDeinterlace ?? true, StudioLabels.Get, StudioLabels.Culture);
        }
        finally { updatingEncoding = false; }
    }
}
