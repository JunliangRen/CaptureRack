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
        1 => (TestSignalRecording.Ffv1Pcm, true),
        2 => RecordingEncodingRules.ReadSelection(VideoOutput, preferredAudio, SourceChannels, 48000,
            VideoBitrate.Text, VideoLevel.Text, Deinterlace.IsChecked == true),
        _ => (new RecordingEncoding(), true)
    };

    private bool UpdateEncodingControls()
    {
        bool custom = RecordingFormat.SelectedIndex == 2;
        CodecOptions.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (!custom) return true;
        var state = new RecordingEncodingControls(VideoOutput, preferredAudio, SourceChannels, 48000);
        updatingEncoding = true;
        try
        {
            foreach (ComboBoxItem option in AudioCodec.Items)
            {
                var codec = Enum.Parse<RecordingAudioCodec>((string)option.Tag);
                option.IsEnabled = state.AudioOption(codec).Enabled;
                if (codec == state.SelectedAudio) AudioCodec.SelectedItem = option;
            }
        }
        finally { updatingEncoding = false; }
        AudioCodec.Visibility = state.ShowsAudioCodec ? Visibility.Visible : Visibility.Collapsed;
        VideoParameters.Visibility = state.ShowsVideoParameters ? Visibility.Visible : Visibility.Collapsed;
        var (encoding, valid) = SelectedEncoding();
        bool requiresFilter = RecordingEncodingRules.RequiresProgressiveDeinterlaceWarning(encoding.Output, true, encoding.Deinterlace);
        CodecWarning.Text = !valid ? "Enter a bitrate between 1 and 1,000,000 kb/s." :
            requiresFilter ? "Enable software deinterlacing for this interlaced signal." :
            state.ShowsAudioFallback ? $"Recording {SourceChannels} channels as PCM." : "";
        CodecWarning.Visibility = CodecWarning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        return valid && !requiresFilter;
    }
}
