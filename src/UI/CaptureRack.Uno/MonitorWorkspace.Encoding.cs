using System.Globalization;
using CaptureRack.Monitoring.Session;
using CaptureRack.Recording;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace
{
    private bool encodingControlsReady;
    private bool updatingEncoding;
    private RecordingAudioCodec preferredAudio = RecordingAudioCodec.Pcm;
    private int SourceChannels => Scenario.SelectedIndex == 2 ? 8 : 2;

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

    private (RecordingEncoding Encoding, bool BitrateValid) SelectedEncoding() => RecordingFormat.SelectedIndex switch
    {
        1 => RecordingEncodingRules.ReadSelection(VideoOutput, preferredAudio, SourceChannels, 48000,
            VideoBitrate.Text, VideoLevel.Text, Deinterlace.IsChecked == true),
        _ => (new RecordingEncoding(), true)
    };

    internal void ApplyRecordingLanguage()
    {
        CodecOptions.Content = StudioLabels.Get("StudioCodecOptions");
        ChooseDirectory.Content = StudioLabels.Get("Browse");
        RecordingFormat.Header = StudioLabels.Get("EncodingOutputLabel");
        RecordingFormat.ApplyLanguage(StudioLabels.Get);
        VideoLevel.PlaceholderText = StudioLabels.Get("EncodingAuto");
        VideoCodec.Header = StudioLabels.Get("EncodingVideoLabel");
        AudioCodec.Header = StudioLabels.Get("EncodingAudioLabel");
        VideoBitrate.Header = StudioLabels.Get("EncodingBitrateLabel");
        VideoLevel.Header = StudioLabels.Get("EncodingLevelLabel");
        Deinterlace.Content = StudioLabels.Get("EncodingDeinterlace");
        UpdateCommands();
    }

    private readonly RecordingFolderSpace space = new(RecordingFolderSpace.AvailableBytes);
    private readonly DispatcherTimer spaceTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private string? capacityFolder;
    private ulong? freeBytes;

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
        var folder = OutputDirectory.Text;
        if (folder != capacityFolder)
        {
            capacityFolder = folder;
            freeBytes = null;
            query = true;
        }
        if (!presented || closed || !Path.IsPathFullyQualified(folder))
        {
            space.Clear();
            CapacityText.Text = "";
            return;
        }
        if (query) _ = space.RefreshAsync(folder, (_, bytes) => { freeBytes = bytes; RefreshCapacity(); });
        var (encoding, valid) = SelectedEncoding();
        if (freeBytes is not ulong available) { CapacityText.Text = ""; return; }
        var capacity = TestSignalRecording.EstimateCapacity(available, encoding, valid, SourceChannels);
        CapacityText.Text = capacity.Format(StudioLabels.Get, StudioLabels.Culture).Inspector;
    }

    private bool UpdateEncodingControls()
    {
        bool custom = RecordingFormat.SelectedIndex == 1;
        CodecOptions.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (!custom) return true;
        var state = new RecordingEncodingControls(VideoOutput, preferredAudio, SourceChannels, 48000);
        updatingEncoding = true;
        try
        {
            AudioCodec.ApplyAvailability(state, SourceChannels, 48000, StudioLabels.Get);
            foreach (ComboBoxItem option in AudioCodec.Items)
            {
                var codec = Enum.Parse<RecordingAudioCodec>((string)option.Tag);
                if (codec == state.SelectedAudio) AudioCodec.SelectedItem = option;
            }
        }
        finally { updatingEncoding = false; }
        AudioCodec.Visibility = state.ShowsAudioCodec ? Visibility.Visible : Visibility.Collapsed;
        VideoParameters.Visibility = state.ShowsVideoParameters ? Visibility.Visible : Visibility.Collapsed;
        var (encoding, valid) = SelectedEncoding();
        bool requiresFilter = RecordingEncodingRules.RequiresProgressiveDeinterlaceWarning(encoding.Output, true, encoding.Deinterlace);
        CodecWarning.Text = !valid ? StudioLabels.Get("EncodingBadBitrate") :
            requiresFilter ? StudioLabels.Get("EncodingInterlacedWarning") :
            state.ShowsAudioFallback ? string.Format(StudioLabels.Culture, StudioLabels.Get("EncodingAudioFallbackPcm"), SourceChannels) : "";
        CodecWarning.Visibility = CodecWarning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        return valid && !requiresFilter;
    }
}
