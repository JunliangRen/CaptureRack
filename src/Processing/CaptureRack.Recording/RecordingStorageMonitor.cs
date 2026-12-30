namespace CaptureRack.Recording;

public readonly record struct RecordingStorageReading(string? Folder, (ulong AvailableBytes, ulong TotalBytes)? Volume)
{
    public RecordingStorageDisplay Display(string folder, Func<ulong, RecordingCapacity> estimate,
        Func<string, string> localize, IFormatProvider culture)
    {
        RecordingCapacity? capacity = folder.Length != 0 && folder == Folder && Volume is { } current
            ? estimate(current.AvailableBytes) : null;
        return RecordingStorageDisplay.ForFolder(folder, Folder, capacity, Volume?.TotalBytes ?? 0, localize, culture);
    }
}

/// <summary>One monitor per output destination. All state is owned by the presentation context.</summary>
public sealed class RecordingStorageMonitor(Func<string, (ulong AvailableBytes, ulong TotalBytes)?> query)
{
    private readonly RecordingFolderProbe<(ulong AvailableBytes, ulong TotalBytes)> probe = new(query);
    private string? selected;

    public RecordingStorageMonitor() : this(RecordingFolderSpace.QueryVolume) { }

    public RecordingStorageReading Reading { get; private set; }

    public void Clear()
    {
        probe.Clear();
        selected = null;
        Reading = default;
    }

    // The host repaints immediately after an edit. The callback repaints when a measurement arrives.
    public Task RefreshAsync(string folder, Action measured, bool force = false)
    {
        if (selected != folder)
        {
            selected = folder;
            Reading = default;
        }
        else if (!force) return Task.CompletedTask;

        if (!RecordingPaths.IsOutputFolder(folder))
        {
            probe.Clear();
            Reading = new(folder, null);
            return Task.CompletedTask;
        }
        return probe.RefreshAsync(folder, (path, result) =>
        {
            Reading = new(path, result);
            measured();
        });
    }
}
