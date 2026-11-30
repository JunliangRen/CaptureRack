using System.Text.Json;
using CaptureRack.Audio;
using CaptureRack.Core.Settings;

namespace CaptureRack.Uno;

internal sealed record UnoSpeakerPreferences : DesktopPreferences
{
    public string DeviceId { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public AudioMonitorRoute Route { get; init; } = AudioMonitorRoute.Default;

    public static SettingsFile<UnoSpeakerPreferences> Store(string path) => new(path, json =>
    {
        var defaults = new UnoSpeakerPreferences();
        var profile = json.Deserialize<UnoSpeakerPreferences>() ?? defaults;
        return profile with
        {
            DeviceId = profile.DeviceId ?? "",
            DeviceName = profile.DeviceName ?? "",
            AudioMonitorVolume = double.IsFinite(profile.AudioMonitorVolume)
                ? Math.Clamp(profile.AudioMonitorVolume, 0, 1) : defaults.AudioMonitorVolume,
            SplitPreviewRatio = double.IsFinite(profile.SplitPreviewRatio) ? profile.SplitPreviewRatio : defaults.SplitPreviewRatio,
            Route = profile.Route.Mode == AudioMonitorMode.Downmix ? AudioMonitorRoute.Downmix :
                AudioMonitorRoute.Pair(profile.Route.PairIndex)
        };
    });
}
