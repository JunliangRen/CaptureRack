using System.Globalization;
using CaptureRack.DeckLink;
using CaptureRack.Recording;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private bool updatingEncoding;
    private RecordingAudioCodec preferredAudioCodec = RecordingAudioCodec.Flac8;

    private bool SupportsSoftwareOutput => IsDeckLinkActive || IsDirectShowActive || IsTestSignalActive;
    private RecordingOutput SelectedRecordingOutput =>
        RecordingOutputPicker?.SelectedIndex == 1 && VideoCodecPicker?.SelectedItem is ComboBoxItem { Tag: string tag } &&
        Enum.TryParse<RecordingOutput>(tag, out var codec) ? codec : RecordingOutput.Native;

    private int RecordingAudioChannels => IsDirectShowActive ? directShowCapabilitiesView.RecordingAudioChannels :
        IsTestSignalActive || IsDeckLinkActive && deckLinkInspector.SelectedAudioSource != null ? (int)ActiveDeckLinkAudioChannels : 0;

    private int RecordingAudioSampleRate => IsDirectShowActive ? directShowCapabilitiesView.RecordingAudioRate : 48000;

    private bool HasInvalidSoftwareBitrate =>
        SupportsSoftwareOutput &&
        RecordingEncoding.HasVideoBitrate(SelectedRecordingOutput) &&
        !RecordingEncodingRules.ValidateBitrateText(RecordingBitrateBox?.Text).IsValid;

    private void BindRecordingOutput()
    {
        updatingEncoding = true;
        OutputStorageCard.ApplyEncodingLanguage(L);
        var outputIdx = RecordingOutputPicker.SelectedIndex;
        if (outputIdx >= 0)
        {
            RecordingOutputPicker.SelectedIndex = -1;
            RecordingOutputPicker.SelectedIndex = outputIdx;
        }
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
        preferredAudioCodec = RecordingEncodingRules.RestoreAudioPreference(output, encoding?.AudioCodec);
        RecordingBitrateBox.Text = encoding?.VideoKbps?.ToString(CultureInfo.InvariantCulture) ?? "";
        RecordingLevelBox.Text = encoding?.Level ?? "";
        RecordingDeinterlaceBox.IsChecked = encoding?.Deinterlace == true;
        updatingEncoding = false;
        UpdateRecordingEncodingControls();
    }

    private (RecordingEncoding Encoding, bool BitrateValid) ReadEncodingSelection(bool savePreference = false) =>
        RecordingEncodingRules.ReadSelection(SelectedRecordingOutput, preferredAudioCodec, RecordingAudioChannels,
            RecordingAudioSampleRate, RecordingBitrateBox?.Text, RecordingLevelBox?.Text,
            RecordingDeinterlaceBox?.IsChecked == true, savePreference);

    private RecordingEncoding ReadRecordingEncoding(bool validate = true, bool savePreference = false)
    {
        var (encoding, bitrateValid) = ReadEncodingSelection(savePreference);
        if (validate && !bitrateValid)
            throw new ArgumentException(L("EncodingBadBitrate"));
        return encoding;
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
        bool editable = !IsCaptureRecording && !recordingTransition && !(IsRfActive && rfInspector.IsPlayback);
        OutputStorageCard.SetEncodingEditable(editable);
        updatingEncoding = true;
        try
        {
            var controls = new RecordingEncodingControls(SelectedRecordingOutput, preferredAudioCodec,
                RecordingAudioChannels, RecordingAudioSampleRate);
            OutputStorageCard.ShowEncoding(SupportsSoftwareOutput, controls,
                controls.ShowsVideoParameters ? CurrentSourceIsInterlaced() : null, L, CultureInfo.CurrentCulture);
        }
        finally { updatingEncoding = false; }
    }
}
