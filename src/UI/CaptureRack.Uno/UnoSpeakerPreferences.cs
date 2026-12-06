using System.Text.Json;
using CaptureRack.Audio;
using CaptureRack.Recording;
using CaptureRack.Core.Settings;

namespace CaptureRack.Uno;

internal sealed record UnoSpeakerPreferences : DesktopPreferences
{
    public CaptureRack.App.FireWireSettings? FireWire { get; init; }
    public CaptureRack.App.DirectShowSettings? Camera { get; init; }
    public CaptureRack.App.DeckLinkSettings? DeckLink { get; init; }
    public CaptureRack.App.RfSettings? Rf { get; init; }
    public string? CaptureBackendId { get; init; }
    public string TestSignalScenario { get; init; } = "Normal";
    public string OutputFolder { get; init; } = "";
    public string RecordingLabel { get; init; } = "";
    public bool SoftwareEncoding { get; init; }
    public RecordingEncoding CustomEncoding { get; init; } = new(RecordingOutput.Ffv1, AudioCodec: RecordingAudioCodec.Flac8);
    public string DeviceId { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public AudioMonitorRoute Route { get; init; } = AudioMonitorRoute.Default;

    public static SettingsFile<UnoSpeakerPreferences> Store(string path) => new(path, json =>
    {
        var defaults = new UnoSpeakerPreferences();
        var profile = json.Deserialize<UnoSpeakerPreferences>() ?? defaults;
        return profile with
        {
            CustomEncoding = profile.CustomEncoding is { IsSoftware: true } codec && Enum.IsDefined(codec.Output)
                ? codec : defaults.CustomEncoding,
            OutputFolder = profile.OutputFolder?.Trim() ?? "",
            RecordingLabel = profile.RecordingLabel?.Trim() ?? "",
            TestSignalScenario = profile.TestSignalScenario ?? defaults.TestSignalScenario,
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
