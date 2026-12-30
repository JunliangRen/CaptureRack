using CaptureRack.Monitoring.Video;
using CaptureRack.Audio;

namespace CaptureRack.Uno;

public sealed partial class MainPage
{
    private void BindMonitorOptions()
    {
        new Studio.StudioMonitorBindings
        {
            ScanChanged = SyncScanControls,
            SetDeinterlace = ChangeDeinterlace,
            SetAspect = tag => ChangeDisplay(p => p with { PreviewAspectRatio = tag }),
            SetMatrix = tag => ChangeDisplay(p => p with { PreviewColorMatrix = tag }),
            SetSafeArea = enabled => ChangeDisplay(p => p with { ShowSafeArea = enabled }),
            SetNtscGuide = enabled => ChangeDisplay(p => p with { ShowNtsc480Guide = enabled }),
            ToggleListening = ToggleSpeaker,
            SetVolume = gain => { MonitorContent.SetVolume(gain); SyncMonitorOptions(); },
            SetRoute = MonitorContent.SelectRoute,
            RefreshOutputs = async () => await RefreshSpeakerDevicesAsync(),
            SelectOutput = SelectSpeaker
        }.Bind(SettingsPage, MonitorContent.AudioPanel, MonitorContent.Options, RfContent.Options);
    }

    private void ToggleSpeaker()
    {
        MonitorContent.ToggleListening(rfSelected && RfContent.HasMonitorAudio);
        SyncMonitorOptions();
    }

    private void SelectSpeaker(PlaybackDevice device)
    {
        MonitorContent.SetSpeakerDevice(device);
        SyncMonitorOptions();
        SettingsPage.ShowAudioOutputs(audioOutputs, device.Id, device.Name, StudioLabels.Get);
    }

    private bool ActiveDeinterlaceLocked => SourceHasMonitor &&
        (rfSelected ? RfContent.Options : MonitorContent.Options).Scan.DeinterlaceLocked;

    private void ChangeDeinterlace(string tag)
    {
        if (!ActiveDeinterlaceLocked) ChangeDisplay(p => p with { PreviewDeinterlace = tag });
    }

    private void ChangeDisplay(Func<UnoSpeakerPreferences, UnoSpeakerPreferences> change)
    {
        if (applyingAppearance) return;
        var settings = change(MonitorContent.SpeakerPreferences);
        MonitorContent.SetDisplayPreferences(settings);
        SyncMonitorOptions();
        SyncDisplaySettings(settings);
    }

    private static MonitorOptionsState MonitorOptions(UnoSpeakerPreferences p, bool locked, bool listening) =>
        new(p.PreviewDeinterlace, locked, p.PreviewAspectRatio, p.PreviewColorMatrix,
            p.ShowSafeArea, p.ShowNtsc480Guide, listening, p.AudioMonitorVolume);

    private void SyncDisplaySettings(UnoSpeakerPreferences settings) =>
        SettingsPage.SyncSelections(settings.Theme, StudioLabels.Culture.Name, MonitorContent.LayoutSelection.DefaultTag,
            MonitorOptions(settings, ActiveDeinterlaceLocked, settings.AudioMonitorEnabled));

    private void SyncScanControls()
    {
        var settings = MonitorContent.SpeakerPreferences;
        SyncOptionControls(settings, false);
        SyncDisplaySettings(settings);
    }

    private void SyncMonitorOptions(bool languageChanged = false)
    {
        var p = MonitorContent.SpeakerPreferences;
        var rfPreferences = p with { AudioMonitorEnabled = MonitorContent.Listening.RfEnabled };
        RfContent.ApplyPreferences(rfPreferences);
        SyncOptionControls(p, languageChanged);
    }

    private void SyncOptionControls(UnoSpeakerPreferences p, bool languageChanged)
    {
        foreach (var bar in new[] { MonitorContent.Options, RfContent.Options })
        {
            bool enabled = MonitorContent.Listening.EnabledFor(bar == RfContent.Options);
            var state = MonitorOptions(p, bar.Scan.DeinterlaceLocked, enabled);
            if (languageChanged) bar.ApplyLanguage(StudioLabels.Get, state);
            else bar.SyncState(state);
            bar.ShowAudioOutputs(audioOutputs, p.DeviceId, p.DeviceName, StudioLabels.Get);
        }
    }
}
