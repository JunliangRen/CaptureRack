using System.Runtime.InteropServices;

namespace CaptureRack.Recording.Windows;

public static partial class WindowsDiskSpace
{
    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceEx(string directory, out ulong availableBytes,
        out ulong totalBytes, out ulong freeBytes);

    public static (ulong AvailableBytes, ulong TotalBytes)? Query(string directory)
    {
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            return null;

        var path = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        return GetDiskFreeSpaceEx(path, out var available, out var total, out _) ? (available, total) : null;
    }
}
