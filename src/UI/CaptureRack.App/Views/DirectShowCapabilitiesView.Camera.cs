using CaptureRack.Camera;
using CaptureRack.DirectShow.Windows.Capture;

namespace CaptureRack.App.Views;

public sealed partial class DirectShowCapabilitiesView
{
    private Studio.StudioCameraControls CameraSettings => SourceCard.CameraSettings;
    private bool CanAccessCameraControls => capabilities is not null && operation is null && !IsStopping && !IsRecording;

    private void UpdateCameraControlState() => CameraSettings.SetAvailability(capabilities != null, CanAccessCameraControls);

    private void SetCameraControls(IEnumerable<DirectShowControl> controls, string? selected) =>
        CameraSettings.SetControls(controls.Select(control => new CameraProperty(control.Id, control.Minimum, control.Maximum,
            control.Step, control.DefaultValue, control.Value, control.SupportedModes.HasFlag(DirectShowControlMode.Auto),
            control.SupportedModes.HasFlag(DirectShowControlMode.Manual), control.CurrentMode.HasFlag(DirectShowControlMode.Auto))
        {
            Choices = control.Choices?.Select(value => new CameraPropertyChoice(value, $"{value}°")).ToArray(),
            IsToggle = control.Id is "LowLightCompensation" or "BacklightCompensation" or "ColorEnable" &&
                control is { Minimum: 0, Maximum: 1, Step: 1 }
        }), selected);

    private async Task AccessCameraControlsAsync(CameraPropertyChange? edit)
    {
        if (!CanAccessCameraControls || capabilities?.Device is not { } device)
            return;
        var selected = CameraSettings.SelectedId;
        var change = edit == null ? null : new DirectShowControlChange(edit.Id, edit.Value,
            edit.Automatic ? DirectShowControlMode.Auto : DirectShowControlMode.Manual);
        await RunAsync(async token =>
        {
            var controls = liveSession.Preview is { } live
                ? await live.AccessCameraControlsAsync(change, token)
                : await DirectShowInspectionClient.RunAsync<DirectShowControl[]>(
                    new(DirectShowInspectionOperation.Controls, device.Id, ControlChange: change), token);
            token.ThrowIfCancellationRequested();
            SetCameraControls(controls, selected);
        }, allowPreview: true);
    }

    // Keep the WinUI option types available to clients compiled against earlier builds.
    public sealed record CameraControlOption(DirectShowControl Control, string Label);
    public sealed record CameraValueOption(int Value, string Label);
}
