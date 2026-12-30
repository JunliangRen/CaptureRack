using CaptureRack.App.Controls;
using CaptureRack.App.Views;
using CaptureRack.Audio;

namespace CaptureRack.Studio;

/// <summary>One set of host commands for Settings, the broadcast meter and each monitor toolbar.</summary>
internal sealed class StudioMonitorBindings
{
    public required Action ScanChanged { get; init; }
    public required Action<string> SetDeinterlace { get; init; }
    public required Action<string> SetAspect { get; init; }
    public required Action<string> SetMatrix { get; init; }
    public required Action<bool> SetSafeArea { get; init; }
    public required Action<bool> SetNtscGuide { get; init; }
    public required Action ToggleListening { get; init; }
    public required Action<double> SetVolume { get; init; }
    public required Action<AudioMonitorRoute> SetRoute { get; init; }
    public required Action RefreshOutputs { get; init; }
    public required Action<PlaybackDevice> SelectOutput { get; init; }

    public void Bind(SettingsView settings, BroadcastMeterControl meter, params PreviewMonitorOptionsBar[] bars)
    {
        settings.PreviewDeinterlaceChanged += (_, tag) => SetDeinterlace(tag);
        settings.PreviewAspectChanged += (_, tag) => SetAspect(tag);
        settings.PreviewMatrixChanged += (_, tag) => SetMatrix(tag);
        settings.AudioOutputsRequested += (_, _) => RefreshOutputs();
        settings.AudioOutputChanged += (_, device) => SelectOutput(device);
        meter.MonitorRouteSelected += (_, route) => SetRoute(route);

        foreach (var bar in bars)
        {
            bar.Scan.Changed += ScanChanged;
            bar.DeinterlaceChanged += (_, tag) => SetDeinterlace(tag);
            bar.AspectChanged += (_, tag) => SetAspect(tag);
            bar.MatrixChanged += (_, tag) => SetMatrix(tag);
            bar.SafeAreaChanged += (_, value) => SetSafeArea(value);
            bar.Ntsc480GuideChanged += (_, value) => SetNtscGuide(value);
            bar.AudioMonitorToggled += (_, _) => ToggleListening();
            bar.AudioMonitorVolumeChanged += (_, volume) => SetVolume(volume);
            bar.AudioMonitorRouteChanged += (_, route) => SetRoute(route);
            bar.AudioOutputsRequested += (_, _) => RefreshOutputs();
            bar.AudioOutputChanged += (_, device) => SelectOutput(device);
        }
    }
}
