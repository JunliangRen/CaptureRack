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
        if (sender == AudioCodec && AudioCodec.SelectedItem is ComboBoxItem audio)
            preferredAudio = Enum.Parse<RecordingAudioCodec>((string)audio.Tag);
        UpdateCommands();
    }

    private void Deinterlace_Click(object sender, RoutedEventArgs e) => UpdateCommands();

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
        OutputCard.RecordingOutputLabel.Text = StudioLabels.Get("EncodingOutputLabel");
        OutputCard.VideoCodecLabel.Text = StudioLabels.Get("EncodingVideoLabel");
        OutputCard.AudioCodecLabel.Text = StudioLabels.Get("EncodingAudioLabel");
        OutputCard.RecordingBitrateLabel.Text = StudioLabels.Get("EncodingBitrateLabel");
        OutputCard.RecordingLevelLabel.Text = StudioLabels.Get("EncodingLevelLabel");
        OutputCard.RecordingBitrateErrorText.Text = StudioLabels.Get("EncodingBadBitrate");
        OutputCard.RecordingInterlacedWarningText.Text = StudioLabels.Get("EncodingInterlacedWarning");
        OutputCard.EnableDeinterlaceQuickButton.Content = StudioLabels.Get("EncodingEnableDeinterlace");
        OutputCard.BitratePresetAutoBtn.Content = StudioLabels.Get("EncodingAuto");
        RecordingFormat.ApplyLanguage(StudioLabels.Get);
        VideoLevel.PlaceholderText = StudioLabels.Get("EncodingAuto");
        Deinterlace.Content = StudioLabels.Get("EncodingDeinterlace");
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
        OutputCard.RecordingEncodingPanel.Visibility = FireWireSelected || !sourceAvailable ? Visibility.Collapsed : Visibility.Visible;
        bool custom = !FireWireSelected && sourceAvailable && RecordingFormat.SelectedIndex == 1;
        OutputCard.VideoCodecPanel.Visibility = OutputCard.AudioCodecPanel.Visibility =
            OutputCard.RecordingEncoderParameters.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (!custom) return true;
        var state = new RecordingEncodingControls(VideoOutput, preferredAudio, SourceChannels, SourceRate);
        updatingEncoding = true;
        try
        {
            AudioCodec.ApplyAvailability(state, SourceChannels, SourceRate, StudioLabels.Get);
            foreach (ComboBoxItem option in AudioCodec.Items)
            {
                var codec = Enum.Parse<RecordingAudioCodec>((string)option.Tag);
                if (codec == state.SelectedAudio) AudioCodec.SelectedItem = option;
            }
        }
        finally { updatingEncoding = false; }
        OutputCard.AudioCodecPanel.Visibility = state.ShowsAudioCodec ? Visibility.Visible : Visibility.Collapsed;
        OutputCard.RecordingEncoderParameters.Visibility = state.ShowsVideoParameters ? Visibility.Visible : Visibility.Collapsed;
        var (encoding, valid) = SelectedEncoding();
        bool requiresFilter = RecordingEncodingRules.RequiresProgressiveDeinterlaceWarning(encoding.Output, camera?.HasDeinterlace ?? true, encoding.Deinterlace);
        OutputCard.RecordingBitrateErrorBanner.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        OutputCard.RecordingInterlacedBanner.Visibility = requiresFilter ? Visibility.Visible : Visibility.Collapsed;
        OutputCard.AudioCodecFallbackHint.Text = state.ShowsAudioFallback
            ? string.Format(StudioLabels.Culture, StudioLabels.Get("EncodingAudioFallbackPcm"), SourceChannels) : "";
        OutputCard.AudioCodecFallbackHint.Visibility = state.ShowsAudioFallback ? Visibility.Visible : Visibility.Collapsed;
        return valid && !requiresFilter;
    }
}
