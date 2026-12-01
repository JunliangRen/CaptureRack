using CaptureRack.Recording.Windows;

namespace CaptureRack.Recording;

// All requests and callbacks use one presentation context. A slow filesystem gets one worker.
public sealed class RecordingFolderSpace(Func<string, ulong?> query)
{
    private (string Path, Action<string, ulong?> Display)? requested;
    private bool reading;

    public void Clear() => requested = null;

    public async Task RefreshAsync(string folder, Action<string, ulong?> display)
    {
        requested = (folder, display);
        if (reading) return;
        reading = true;
        try
        {
            while (requested is { Path: var path })
            {
                ulong? bytes;
                try { bytes = await Task.Run(() => query(path)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    bytes = null;
                }
                if (requested is not { } latest || latest.Path != path) continue;
                requested = null;
                latest.Display(path, bytes);
            }
        }
        finally { reading = false; }
    }

    public static ulong? AvailableBytes(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) return null;
        var directory = new DirectoryInfo(folder);
        while (directory != null)
        {
            try
            {
                if ((File.GetAttributes(directory.FullName) & FileAttributes.Directory) == 0) return null;
                return OperatingSystem.IsWindows() ? WindowsDiskSpace.Query(directory.FullName)?.AvailableBytes :
                    checked((ulong)new DriveInfo(directory.FullName).AvailableFreeSpace);
            }
            catch (FileNotFoundException) { directory = directory.Parent; }
            catch (DirectoryNotFoundException) { directory = directory.Parent; }
        }
        return null;
    }
}
