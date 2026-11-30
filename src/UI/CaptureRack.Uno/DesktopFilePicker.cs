using Windows.Storage;
using Windows.Storage.Pickers;

namespace CaptureRack.Uno;

internal static class DesktopFilePicker
{
    internal static async Task<StorageFile?> PickAsync(IEnumerable<string> extensions)
    {
        var picker = new FileOpenPicker();
        // Linux portal globs are case-sensitive, and macOS has no UTI for some capture formats.
        // Both hosts rely on the reader's case-insensitive format validation.
        foreach (var extension in OperatingSystem.IsWindows() ? extensions : ["*"])
            picker.FileTypeFilter.Add(extension);
        return await picker.PickSingleFileAsync();
    }
}
