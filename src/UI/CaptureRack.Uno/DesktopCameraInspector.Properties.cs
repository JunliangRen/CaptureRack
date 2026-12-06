using CaptureRack.Camera;
using CaptureRack.Camera.Linux;
using CaptureRack.Camera.MacOS;

namespace CaptureRack.Uno;

internal sealed partial class DesktopCameraInspector
{
    private string? propertyError;
    private volatile CameraPropertyAccess? liveProperties;

    private void UpdatePropertyAvailability()
    {
        bool available = !disposed && probe != null;
        Card.CameraSettings.SetAvailability(available, available && operation == null && !IsRecording && !IsStopping &&
            (!IsCapturing || (OperatingSystem.IsMacOS() ? actual != null : liveProperties != null)));
    }

    private static Task<CameraProperty[]> AccessPropertiesAsync(string deviceId, CameraPropertyAccess? live,
        CameraPropertyChange? change, CancellationToken token) => Task.Run(() =>
    {
        if (live != null) return live(change, token);
        if (OperatingSystem.IsMacOS()) return AvCamera.AccessProperties(deviceId, change, token);
        if (OperatingSystem.IsLinux()) return V4l2Controls.Access(deviceId, change, token);
        throw new PlatformNotSupportedException();
    }, token);

    private async Task AccessCameraPropertiesAsync(CameraPropertyChange? change)
    {
        if (disposed || operation != null || IsRecording || IsStopping ||
            Card.DevicePicker.SelectedItem is not CameraInspectorDevice device) return;
        var live = liveProperties;
        if (IsCapturing && (OperatingSystem.IsMacOS() ? actual == null : live == null)) return;
        using var pending = new CancellationTokenSource();
        operation = pending;
        var token = pending.Token;
        var selectedId = Card.CameraSettings.SelectedId;
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            var properties = await AccessPropertiesAsync(device.Id, live, change, token);
            token.ThrowIfCancellationRequested();
            if (live != null && !ReferenceEquals(live, liveProperties)) return;
            propertyError = null;
            DisplayNotice();
            Card.CameraSettings.SetControls(properties, selectedId);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                propertyError = error.Message;
                DisplayNotice();
            }
        }
        finally
        {
            if (ReferenceEquals(operation, pending))
            {
                operation = null;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
