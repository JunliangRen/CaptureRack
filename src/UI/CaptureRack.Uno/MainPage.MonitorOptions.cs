using CaptureRack.App.Controls;
using CaptureRack.Audio;

namespace CaptureRack.Uno;

public sealed partial class MainPage
{
    private void BindMonitorOptions(PreviewMonitorOptionsBar bar)
    {
        bar.DeinterlaceChanged += (_, tag) => ChangeDisplay(p => p with { PreviewDeinterlace = tag });
        bar.AspectChanged += (_, tag) => ChangeDisplay(p => p with { PreviewAspectRatio = tag });
        bar.MatrixChanged += (_, tag) => ChangeDisplay(p => p with { PreviewColorMatrix = tag });
        bar.SafeAreaChanged += (_, value) => ChangeDisplay(p => p with { ShowSafeArea = value });
        bar.Ntsc480GuideChanged += (_, value) => ChangeDisplay(p => p with { ShowNtsc480Guide = value });
        bar.AudioMonitorToggled += (_, _) => ToggleSpeaker();
        bar.AudioMonitorVolumeChanged += (_, gain) => { MonitorContent.SetVolume(gain); SyncMonitorOptions(); };
        bar.AudioMonitorRouteChanged += (_, route) => MonitorContent.SelectRoute(route);
        bar.AudioOutputChanged += (_, device) => SelectSpeaker(device);
        bar.AudioOutputsRequested += async (_, _) => await RefreshSpeakerDevicesAsync();
    }

    private void ToggleSpeaker()
    {
        MonitorContent.SetListening(!MonitorContent.SpeakerPreferences.AudioMonitorEnabled);
        SyncMonitorOptions();
    }

    private void SelectSpeaker(PlaybackDevice device)
    {
        MonitorContent.SetSpeakerDevice(device);
        SyncMonitorOptions();
        SettingsPage.ShowAudioOutputs(audioOutputs, device.Id, device.Name, StudioLabels.Get);
    }

    private void ChangeDisplay(Func<UnoSpeakerPreferences, UnoSpeakerPreferences> change)
    {
        if (applyingAppearance) return;
        var settings = change(MonitorContent.SpeakerPreferences);
        MonitorContent.SetDisplayPreferences(settings);
        SyncMonitorOptions();
        SettingsPage.SyncSelections(settings.Theme, StudioLabels.Culture.Name, settings.WorkspaceLayout,
            settings.PreviewDeinterlace, false, settings.PreviewAspectRatio, settings.PreviewColorMatrix);
    }

    private void SyncMonitorOptions(bool languageChanged = false)
    {
        var p = MonitorContent.SpeakerPreferences;
        RfContent.ApplyPreferences(p);
        foreach (var bar in new[] { MonitorContent.Options, RfContent.Options })
        {
            if (languageChanged)
                bar.ApplyLanguage(StudioLabels.Get, p.PreviewDeinterlace, false, p.PreviewAspectRatio, p.PreviewColorMatrix,
                    p.ShowSafeArea, p.ShowNtsc480Guide, p.AudioMonitorEnabled, p.AudioMonitorVolume);
            else
                bar.SyncState(p.PreviewDeinterlace, false, p.PreviewAspectRatio, p.PreviewColorMatrix,
                    p.ShowSafeArea, p.ShowNtsc480Guide, p.AudioMonitorEnabled, p.AudioMonitorVolume);
            bar.ShowAudioOutputs(audioOutputs, p.DeviceId, p.DeviceName, StudioLabels.Get);
        }
    }
}
