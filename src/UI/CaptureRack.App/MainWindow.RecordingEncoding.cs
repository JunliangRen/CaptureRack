using System.Globalization;
using CaptureRack.DeckLink;
using CaptureRack.Recording;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private bool SupportsSoftwareOutput => IsDeckLinkActive || IsDirectShowActive || IsTestSignalActive;
    private RecordingOutput SelectedRecordingOutput => OutputStorageCard?.SelectedOutput ?? RecordingOutput.Native;

    private int RecordingAudioChannels => IsDirectShowActive ? directShowCapabilitiesView.RecordingAudioChannels :
        IsTestSignalActive || IsDeckLinkActive && deckLinkInspector.SelectedAudioSource != null ? (int)ActiveDeckLinkAudioChannels : 0;

    private int RecordingAudioSampleRate => IsDirectShowActive ? directShowCapabilitiesView.RecordingAudioRate : 48000;

    private bool HasInvalidSoftwareBitrate =>
        SupportsSoftwareOutput &&
        RecordingEncoding.HasVideoBitrate(SelectedRecordingOutput) &&
        !RecordingEncodingRules.ValidateBitrateText(RecordingBitrateBox?.Text).IsValid;

    private void BindRecordingOutput()
    {
        OutputStorageCard.ApplyEncodingLanguage(L);
        UpdateRecordingEncodingControls();
    }

    private void RestoreRecordingEncoding(RecordingEncoding? encoding, RecordingEncoding? editor = null)
    {
        OutputStorageCard.RestoreEncoding(encoding?.IsSoftware == true, editor ?? encoding);
        UpdateRecordingEncodingControls();
    }

    private (RecordingEncoding Encoding, bool BitrateValid) ReadEncodingSelection(bool savePreference = false) =>
        OutputStorageCard.ReadEncoding(RecordingAudioChannels, RecordingAudioSampleRate, savePreference);

    private RecordingEncoding ReadRecordingEncoding(bool validate = true, bool savePreference = false)
    {
        var (encoding, bitrateValid) = ReadEncodingSelection(savePreference);
        if (validate && !bitrateValid)
            throw new ArgumentException(L("EncodingBadBitrate"));
        return encoding;
    }

    private void RecordingOutputChanged()
    {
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
        var controls = new RecordingEncodingControls(SelectedRecordingOutput, OutputStorageCard.PreferredAudio,
            RecordingAudioChannels, RecordingAudioSampleRate);
        OutputStorageCard.ShowEncoding(SupportsSoftwareOutput, controls,
            controls.ShowsVideoParameters ? CurrentSourceIsInterlaced() : null, L, CultureInfo.CurrentCulture);
    }
}
