using System.Globalization;
using CaptureRack.App.Controls;
using CaptureRack.DeckLink;
using CaptureRack.Recording;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private bool updatingEncoding;
    private bool encoderParamsWereVisible;
    private RecordingAudioCodec preferredAudioCodec = RecordingAudioCodec.Flac8;

    private bool SupportsSoftwareOutput => IsDeckLinkActive || IsDirectShowActive || IsTestSignalActive;
    private RecordingOutput SelectedRecordingOutput =>
        RecordingOutputPicker?.SelectedIndex == 1 && VideoCodecPicker?.SelectedItem is ComboBoxItem { Tag: string tag } &&
        Enum.TryParse<RecordingOutput>(tag, out var codec) ? codec : RecordingOutput.Native;

    private int RecordingAudioChannels => IsDirectShowActive ? directShowCapabilitiesView.RecordingAudioChannels :
        IsTestSignalActive || IsDeckLinkActive && deckLinkInspector.SelectedAudioSource != null ? (int)ActiveDeckLinkAudioChannels : 0;

    private bool CanEncodeAudio(RecordingAudioCodec codec) =>
        RecordingEncoding.SupportsAudio(codec, RecordingAudioChannels, IsDirectShowActive ? directShowCapabilitiesView.RecordingAudioRate : 48000);

    private bool HasInvalidSoftwareBitrate =>
        SupportsSoftwareOutput &&
        RecordingEncoding.HasVideoBitrate(SelectedRecordingOutput) &&
        !EncodingUxHelper.ValidateBitrateText(RecordingBitrateBox?.Text).IsValid;

    private void BindRecordingOutput()
    {
        NativeOutputItem.Content = L("EncodingNative");
        SoftwareOutputItem.Content = L("EncodingSoftware");
        VideoCodecLabel.Text = L("EncodingVideoLabel");
        AudioCodecLabel.Text = L("EncodingAudioLabel");
        AutomationProperties.SetName(VideoCodecPicker, VideoCodecLabel.Text);
        AutomationProperties.SetName(AudioCodecPicker, AudioCodecLabel.Text);
        updatingEncoding = true;
        RecordingOutputLabel.Text = L("EncodingOutputLabel");
        RecordingBitrateLabel.Text = L("EncodingBitrateLabel");
        RecordingLevelLabel.Text = L("EncodingLevelLabel");
        AutomationProperties.SetName(RecordingOutputPicker, L("EncodingOutputLabel"));
        AutomationProperties.SetName(RecordingBitrateBox, L("EncodingBitrateLabel"));
        AutomationProperties.SetName(RecordingLevelBox, L("EncodingLevelLabel"));
        RecordingDeinterlaceBox.Content = L("EncodingDeinterlace");
        RecordingLevelBox.PlaceholderText = L("EncodingAuto");
        RecordingBitrateErrorText.Text = L("EncodingBadBitrate");
        RecordingInterlacedWarningText.Text = L("EncodingInterlacedWarning");
        EnableDeinterlaceQuickButton.Content = L("EncodingEnableDeinterlace");
        updatingEncoding = false;
        UpdateRecordingEncodingControls();
    }

    private void RestoreRecordingEncoding(RecordingEncoding? encoding)
    {
        updatingEncoding = true;
        var output = encoding?.Output ?? RecordingOutput.Native;
        RecordingOutputPicker.SelectedIndex = output == RecordingOutput.Native ? 0 : 1;
        VideoCodecPicker.SelectedItem = VideoCodecPicker.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, output.ToString())) ?? VideoCodecPicker.Items[0];
        preferredAudioCodec = encoding?.AudioCodec ??
            (output is RecordingOutput.Native or RecordingOutput.Ffv1 ? RecordingAudioCodec.Flac8 : RecordingAudioCodec.Pcm);
        if (!Enum.IsDefined(preferredAudioCodec))
            preferredAudioCodec = RecordingAudioCodec.Pcm;
        RecordingBitrateBox.Text = encoding?.VideoKbps?.ToString(CultureInfo.InvariantCulture) ?? "";
        RecordingLevelBox.Text = encoding?.Level ?? "";
        RecordingDeinterlaceBox.IsChecked = encoding?.Deinterlace == true;
        updatingEncoding = false;
        UpdateRecordingEncodingControls();
    }

    private RecordingEncoding ReadRecordingEncoding(bool validate = true, bool savePreference = false)
    {
        var output = SelectedRecordingOutput;
        var audio = !savePreference && !CanEncodeAudio(preferredAudioCodec) ? RecordingAudioCodec.Pcm : preferredAudioCodec;
        if (!RecordingEncoding.HasVideoBitrate(output))
            return new(output, AudioCodec: audio);
        var (isValid, parsed) = EncodingUxHelper.ValidateBitrateText(RecordingBitrateBox.Text);
        if (!isValid && validate)
            throw new ArgumentException(L("EncodingBadBitrate"));
        var level = RecordingLevelBox.Text.Trim();
        return new(output, parsed, level.Length == 0 ? null : level, RecordingDeinterlaceBox.IsChecked == true, audio);
    }

    private void RecordingOutputChanged(object sender, RoutedEventArgs e)
    {
        if (updatingEncoding || RecordingDeinterlaceBox is null)
            return;
        if (ReferenceEquals(sender, AudioCodecPicker))
            preferredAudioCodec = (RecordingAudioCodec)AudioCodecPicker.SelectedIndex;
        if (ReferenceEquals(sender, VideoCodecPicker))
        {
            updatingEncoding = true;
            RecordingLevelBox.Text = "";
            updatingEncoding = false;
        }
        UpdateRecordingFilenamePreview();
        UpdateConfigurationStatus();
        UpdateControls();
        SettingsChanged();
    }

    private void DefaultBitrate_Click(object sender, RoutedEventArgs e) => RecordingBitrateBox.Text = "";

    private void BitratePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string preset } || !RecordingBitrateBox.IsEnabled)
            return;
        RecordingBitrateBox.Text = preset;
    }

    private void EnableDeinterlaceQuick_Click(object sender, RoutedEventArgs e)
    {
        if (RecordingDeinterlaceBox.IsEnabled)
            RecordingDeinterlaceBox.IsChecked = true;
    }

    private bool? CurrentSourceIsInterlaced()
    {
        if (previewFrame is { } frame)
            return frame.IsInterlaced;
        if (IsTestSignalActive)
            return TestSignal.Mode.IsInterlaced;
        if (IsDeckLinkActive)
        {
            if (observedPreviewMode is { } observed)
                return observed.IsInterlaced;
            var mode = deckLinkInspector.SelectedMode;
            if (mode?.Id is { } id && deckLinkInspector.SelectedVideoSource is { } src)
                return src.ModesFor(deckLinkInspector.SelectedVideoFormat).FirstOrDefault(m => m.Id == id)?.IsInterlaced;
        }
        if (LiveMediaSource is { } media)
            return media.HasDeinterlace ? true : null;
        return null;
    }

    private void UpdateRecordingEncodingControls()
    {
        if (RecordingEncodingPanel is null || RecordingDeinterlaceBox is null)
            return;
        RecordingEncodingPanel.Visibility = SupportsSoftwareOutput ? Visibility.Visible : Visibility.Collapsed;
        var editable = !IsCaptureRecording && !recordingTransition && !(IsRfActive && rfInspector.IsPlayback);
        RecordingOutputPicker.IsEnabled = RecordingBitrateBox.IsEnabled = RecordingLevelBox.IsEnabled =
            RecordingDeinterlaceBox.IsEnabled = BitratePresetAutoBtn.IsEnabled =
            BitratePreset15Btn.IsEnabled = BitratePreset25Btn.IsEnabled = BitratePreset50Btn.IsEnabled = editable;
        var selected = SelectedRecordingOutput;
        bool software = selected != RecordingOutput.Native;
        int channels = RecordingAudioChannels;
        VideoCodecPanel.Visibility = software ? Visibility.Visible : Visibility.Collapsed;
        AudioCodecPanel.Visibility = software && channels > 0 ? Visibility.Visible : Visibility.Collapsed;
        VideoCodecPicker.IsEnabled = AudioCodecPicker.IsEnabled = editable;
        FlacCodecItem.IsEnabled = CanEncodeAudio(RecordingAudioCodec.Flac8);
        AacCodecItem.IsEnabled = CanEncodeAudio(RecordingAudioCodec.Aac320);
        Mp2CodecItem.IsEnabled = CanEncodeAudio(RecordingAudioCodec.Mp2384);
        var mp2Label = Mp2CodecItem.IsEnabled || channels is 0 or 2 ? "MP2 · 384 kb/s" :
            string.Format(L("EncodingMp2Unavailable"), channels);
        if (!Equals(Mp2CodecItem.Content, mp2Label))
            Mp2CodecItem.Content = mp2Label;
        updatingEncoding = true;
        AudioCodecPicker.SelectedIndex = CanEncodeAudio(preferredAudioCodec) ? (int)preferredAudioCodec : 0;
        updatingEncoding = false;
        var showParams = RecordingEncoding.HasVideoBitrate(selected);
        if (showParams)
        {
            var kbps = RecordingEncoding.DefaultVideoKbps(selected);
            var label = string.Format(L("EncodingPresetDefaultRate"), kbps / 1000);
            if (!Equals(BitratePresetAutoBtn.Content, label))
                BitratePresetAutoBtn.Content = label;
            var placeholder = kbps.ToString(CultureInfo.InvariantCulture);
            if (RecordingBitrateBox.PlaceholderText != placeholder)
                RecordingBitrateBox.PlaceholderText = placeholder;
        }
        RecordingEncoderParameters.Visibility = showParams ? Visibility.Visible : Visibility.Collapsed;
        if (showParams && !encoderParamsWereVisible && settingsReady)
            StudioFeedback.RevealSubtle(RecordingEncoderParameters, offsetY: 4f, durationMs: 130);
        encoderParamsWereVisible = showParams;

        // Live inline bitrate validation
        var (bitrateValid, _) = EncodingUxHelper.ValidateBitrateText(RecordingBitrateBox.Text);
        RecordingBitrateErrorBanner.Visibility = showParams && !bitrateValid ? Visibility.Visible : Visibility.Collapsed;

        // Interlaced warning + one-click software deinterlace helper for H.265 / AV1
        var warnInterlaced = showParams && EncodingUxHelper.RequiresProgressiveDeinterlaceWarning(
            selected, CurrentSourceIsInterlaced(), RecordingDeinterlaceBox.IsChecked == true);
        RecordingInterlacedBanner.Visibility = warnInterlaced ? Visibility.Visible : Visibility.Collapsed;
        EnableDeinterlaceQuickButton.IsEnabled = editable;

        RecordingEncodingHint.Text = L(selected switch
        {
            RecordingOutput.Native => "EncodingNativeHint",
            RecordingOutput.Av1 or RecordingOutput.H265 => "EncodingProgressiveHint",
            _ => "EncodingLive"
        });
    }

}
