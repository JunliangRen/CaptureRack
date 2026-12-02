using CaptureRack.Recording;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioAudioPicker : ComboBox
{
    public StudioAudioPicker()
    {
        Items.Add(new ComboBoxItem { Tag = "Pcm", Content = "PCM" });
        Items.Add(new ComboBoxItem { Tag = "Flac8", Content = "FLAC 8" });
        Items.Add(new ComboBoxItem { Tag = "Aac320", Content = "AAC-LC · 320 kb/s" });
        Items.Add(new ComboBoxItem { Tag = "Mp2384", Content = "MP2 · 384 kb/s" });
    }

    internal void ApplyAvailability(RecordingEncodingControls controls, int channels, int sampleRate, Func<string, string> localize)
    {
        foreach (ComboBoxItem item in Items)
        {
            var codec = Enum.Parse<RecordingAudioCodec>((string)item.Tag);
            var (enabled, reason) = controls.AudioOption(codec);
            var label = codec switch
            {
                RecordingAudioCodec.Flac8 => "FLAC 8",
                RecordingAudioCodec.Aac320 => "AAC-LC · 320 kb/s",
                RecordingAudioCodec.Mp2384 => "MP2 · 384 kb/s",
                _ => "PCM"
            };
            item.IsEnabled = enabled;
            var text = reason switch
            {
                not null when codec == RecordingAudioCodec.Flac8 =>
                    string.Format(localize("EncodingMaxEightChannelsUnavailable"), label, channels),
                RecordingAudioSupport.UnsupportedChannels =>
                    string.Format(localize(codec == RecordingAudioCodec.Mp2384 ? "EncodingMp2Unavailable" : "EncodingAacChannelsUnavailable"), channels),
                RecordingAudioSupport.UnsupportedSampleRate => string.Format(localize("EncodingAudioRateUnavailable"), label, sampleRate),
                _ => label
            };
            if (!Equals(item.Content, text)) item.Content = text;
        }
    }
}
