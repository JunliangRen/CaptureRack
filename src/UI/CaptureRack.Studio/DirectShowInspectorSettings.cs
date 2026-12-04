using System.Text.Json.Serialization;

namespace CaptureRack.App;

internal sealed record DirectShowSettings
{
    public string? DeviceId { get; init; }
    public string? PinId { get; init; }
    public bool? IsInfrared { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? FramesPerSecond { get; init; }
    public string? Encoding { get; init; }
    public int? VideoFormatIndex { get; init; }
    public int? AudioFormatIndex { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AudioDeviceId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? VideoInputIndex { get; init; }
}

public static class CameraControlEditHelper
{
    public static bool HasPendingChanges(bool currentIsAuto, int currentValue, bool editedIsAuto, int editedValue, bool supportsAuto)
    {
        if (supportsAuto && currentIsAuto != editedIsAuto)
            return true;
        return !editedIsAuto && currentValue != editedValue;
    }

    public static bool CanResetToDefault(int? defaultValue, int editedValue, bool editedIsAuto, bool supportsManual) =>
        defaultValue is { } target && supportsManual && (editedIsAuto || editedValue != target);
}

internal sealed record DirectShowFormatSnapshot(
    string? PinId,
    bool IsInfrared,
    int? Width,
    int? Height,
    double? FramesPerSecond,
    string? Encoding,
    int Index);

internal static class DirectShowSettingsResolver
{
    internal static T? SelectDevice<T>(T[] devices, Func<T, string> id, string? target,
        StringComparison comparison, out bool fallback) where T : class
    {
        var matched = string.IsNullOrWhiteSpace(target) ? null :
            devices.FirstOrDefault(device => string.Equals(id(device), target, comparison));
        fallback = matched == null && !string.IsNullOrWhiteSpace(target);
        return matched ?? devices.FirstOrDefault();
    }

    public static string? ResolveRefreshTargetDeviceId(
        DirectShowSettings saved,
        string? currentlySelectedDeviceId,
        bool isFallbackSelection) =>
        isFallbackSelection ? saved.DeviceId : currentlySelectedDeviceId ?? saved.DeviceId;

    public static int? FindMatchingVideoFormatIndex(
        DirectShowSettings saved,
        IReadOnlyList<DirectShowFormatSnapshot> candidates)
    {
        if (candidates.Count == 0)
            return null;

        bool MatchesMetadata(DirectShowFormatSnapshot f) =>
            (saved.PinId is null || string.Equals(f.PinId, saved.PinId, StringComparison.OrdinalIgnoreCase)) &&
            (saved.IsInfrared is null || f.IsInfrared == saved.IsInfrared) &&
            (saved.Width is null || f.Width == saved.Width) &&
            (saved.Height is null || f.Height == saved.Height) &&
            (saved.FramesPerSecond is null || f.FramesPerSecond == saved.FramesPerSecond) &&
            (saved.Encoding is null || string.Equals(f.Encoding, saved.Encoding, StringComparison.OrdinalIgnoreCase));

        var hasMetadata = saved.Width is not null || saved.Height is not null ||
            saved.Encoding is not null || saved.FramesPerSecond is not null ||
            saved.PinId is not null || saved.IsInfrared is not null;

        if (saved.VideoFormatIndex is { } savedIdx && hasMetadata &&
            candidates.FirstOrDefault(f => f.Index == savedIdx && MatchesMetadata(f)) is { } exact)
            return exact.Index;

        if (hasMetadata && candidates.FirstOrDefault(MatchesMetadata) is { } fullMetadata)
            return fullMetadata.Index;

        if (saved.Width is not null && saved.Height is not null && saved.Encoding is not null &&
            candidates.FirstOrDefault(f => f.Width == saved.Width && f.Height == saved.Height &&
                string.Equals(f.Encoding, saved.Encoding, StringComparison.OrdinalIgnoreCase)) is { } loose)
            return loose.Index;

        if (!hasMetadata && saved.VideoFormatIndex is { } indexOnly &&
            candidates.FirstOrDefault(f => f.Index == indexOnly) is { } byIndex)
            return byIndex.Index;

        return null;
    }

    public static DirectShowSettings Export(
        DirectShowSettings saved,
        string? selectedDeviceId,
        bool isFallbackSelection,
        string? loadedCapabilitiesDeviceId,
        DirectShowFormatSnapshot? video,
        int? audioFormatIndex)
    {
        if (string.IsNullOrWhiteSpace(selectedDeviceId) || isFallbackSelection)
            return saved;

        if (!string.IsNullOrWhiteSpace(loadedCapabilitiesDeviceId) &&
            string.Equals(loadedCapabilitiesDeviceId, selectedDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            return new DirectShowSettings
            {
                DeviceId = selectedDeviceId,
                PinId = video?.PinId,
                IsInfrared = video?.IsInfrared,
                Width = video?.Width,
                Height = video?.Height,
                FramesPerSecond = video?.FramesPerSecond,
                Encoding = video?.Encoding,
                VideoFormatIndex = video?.Index,
                AudioFormatIndex = audioFormatIndex
            };
        }

        if (string.Equals(saved.DeviceId, selectedDeviceId, StringComparison.OrdinalIgnoreCase))
            return saved;

        return new DirectShowSettings { DeviceId = selectedDeviceId };
    }
}
