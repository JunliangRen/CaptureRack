using System.ComponentModel;
using System.Runtime.InteropServices;
using CaptureRack.Recording.Windows;

namespace CaptureRack.Recording;

internal static partial class RecordingFile
{
    // Final media and reports must become visible in a single operation without replacing
    // a destination created after the caller's initial name check.
    internal static void Publish(string source, string destination)
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsFile.MoveWriteThrough(source, destination);
            return;
        }

        const int atFdcwd = -100;
        const uint renameNoReplace = 1, renameExcl = 4;
        int result;
        if (OperatingSystem.IsLinux())
            result = RenameAt2(atFdcwd, source, atFdcwd, destination, renameNoReplace);
        else if (OperatingSystem.IsMacOS())
            result = RenameExclusive(source, destination, renameExcl);
        else
            throw new PlatformNotSupportedException("Recording publication requires Windows, Linux or macOS.");

        if (result != 0)
            throw new IOException($"Could not finalize {destination}.", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    [LibraryImport("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameAt2(int sourceDirectory, string source, int targetDirectory, string target, uint flags);

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "renamex_np", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameExclusive(string source, string target, uint flags);
}
