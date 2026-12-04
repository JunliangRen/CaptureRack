namespace CaptureRack.App;

internal sealed record FireWireSettings
{
    public string? DeviceId { get; init; }
}

internal static class FireWireSettingsResolver
{
    public static string? ResolveRefreshTargetDeviceId(
        FireWireSettings saved,
        string? currentlySelectedDeviceId,
        bool isFallbackSelection) =>
        isFallbackSelection ? saved.DeviceId : currentlySelectedDeviceId ?? saved.DeviceId;

    public static FireWireSettings Export(
        FireWireSettings saved,
        string? selectedDeviceId,
        bool isFallbackSelection) =>
        string.IsNullOrWhiteSpace(selectedDeviceId) || isFallbackSelection
            ? saved
            : new FireWireSettings { DeviceId = selectedDeviceId };
}
