using CaptureRack.Monitoring.Session;
using CaptureRack.Recording;
using CaptureRack.Studio;
using Microsoft.UI.Xaml;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace
{
    private bool encodingControlsReady;
    private int SourceChannels => (camera as IStudioCameraInput)?.RecordingAudioChannels ?? (TestInspector.SelectedScenario == CaptureRack.DeckLink.TestSignalScenario.MultiChannel ? 8 : 2);
    private int SourceRate => (camera as IStudioCameraInput)?.RecordingAudioRate ?? 48000;

    private (RecordingEncoding Encoding, bool BitrateValid) SelectedEncoding() =>
        FireWireSelected || RecordingFormat.SelectedIndex != 1 ? (new RecordingEncoding(), true) :
            OutputCard.ReadEncoding(SourceChannels, SourceRate);

    internal void ApplyRecordingLanguage()
    {
        OutputCard.ApplyDestinationLanguage(StudioLabels.Get);
        OutputCard.ApplyEncodingLanguage(StudioLabels.Get);
        UpdateCommands();
    }

    private readonly RecordingStorageMonitor space = new();
    private readonly DispatcherTimer spaceTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    private void RememberEncoding()
    {
        if (!encodingControlsReady || closed) return;
        var (valid, rate) = RecordingEncodingRules.ValidateBitrateText(VideoBitrate.Text);
        if (!valid) return;
        var encoding = new RecordingEncoding(OutputCard.SoftwareCodec, rate, VideoLevel.Text.Trim(), Deinterlace.IsChecked == true, OutputCard.PreferredAudio);
        SpeakerPreferences = SpeakerPreferences with { SoftwareEncoding = RecordingFormat.SelectedIndex == 1, CustomEncoding = encoding };
    }

    private void RefreshCapacity(bool query = false)
    {
        if (!presented || closed)
        {
            space.Clear();
            return;
        }
        _ = space.RefreshAsync(OutputDirectory.Text.Trim(), ShowCapacity, query);
        ShowCapacity();
    }

    private void ShowCapacity() =>
        OutputCard.ShowStorage(StatusFooter, OutputDirectory.Text.Trim(), space.Reading, EstimateCapacity, StudioLabels.Get, StudioLabels.Culture);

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

    private (bool InvalidBitrate, bool RequiresDeinterlace) UpdateEncodingControls()
    {
        bool available = !FireWireSelected && sourceAvailable;
        var output = available ? OutputCard.SelectedOutput : RecordingOutput.Native;
        return OutputCard.ShowEncoding(available, new(output, OutputCard.PreferredAudio, SourceChannels, SourceRate),
            camera?.HasDeinterlace ?? true, StudioLabels.Get, StudioLabels.Culture);
    }
}
