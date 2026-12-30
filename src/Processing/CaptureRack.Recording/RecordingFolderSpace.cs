using CaptureRack.Recording.Windows;

namespace CaptureRack.Recording;

// All requests and callbacks use one presentation context. A slow filesystem gets one worker.
public sealed class RecordingFolderProbe<T>(Func<string, T?> query) where T : struct
{
    private (string Path, Action<string, T?> Display)? requested;
    private bool reading;
    private long selection;

    public void Clear()
    {
        requested = null;
        selection++;
    }

    public async Task RefreshAsync(string folder, Action<string, T?> display)
    {
        // A -> B -> A must not accept the first read, even if the final path is identical.
        if (requested?.Path != folder) selection++;
        requested = (folder, display);
        if (reading) return;
        reading = true;
        try
        {
            while (requested is { Path: var path })
            {
                var started = selection;
                T? result;
                try { result = await Task.Run(() => query(path)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    result = null;
                }
                if (started != selection || requested is not { } latest) continue;
                requested = null;
                latest.Display(path, result);
            }
        }
        finally { reading = false; }
    }
}

public sealed class RecordingFolderSpace(Func<string, ulong?> query)
{
    private readonly RecordingFolderProbe<ulong> probe = new(query);

    public void Clear() => probe.Clear();
    public Task RefreshAsync(string folder, Action<string, ulong?> display) => probe.RefreshAsync(folder, display);
    public static ulong? AvailableBytes(string folder) => QueryVolume(folder)?.AvailableBytes;

    public static (ulong AvailableBytes, ulong TotalBytes)? QueryVolume(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) return null;
        var directory = new DirectoryInfo(folder);
        while (directory != null)
        {
            try
            {
                if ((File.GetAttributes(directory.FullName) & FileAttributes.Directory) == 0) return null;
                if (OperatingSystem.IsWindows()) return WindowsDiskSpace.Query(directory.FullName);
                var drive = new DriveInfo(directory.FullName);
                return (checked((ulong)drive.AvailableFreeSpace), checked((ulong)drive.TotalSize));
            }
            catch (FileNotFoundException) { directory = directory.Parent; }
            catch (DirectoryNotFoundException) { directory = directory.Parent; }
        }
        return null;
    }
}
