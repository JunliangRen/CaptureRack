using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

namespace CaptureRack.Camera.MacOS;

public static partial class AvCamera
{
    [LibraryImport(Library, EntryPoint = "cr_camera_properties", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint CopyProperties(string device, string? edit, int mode, out nint failure);

    [SupportedOSPlatform("macos")]
    public static CameraProperty[] AccessProperties(string device, CameraPropertyChange? change, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (change?.Automatic == true) throw new ArgumentException("Select a reported AVFoundation mode.", nameof(change));
        var result = CopyProperties(device, change?.Id, change?.Value ?? 0, out var failure);
        try
        {
            if (result == 0) throw new IOException(Marshal.PtrToStringUTF8(failure) ?? "Could not read camera properties.");
            return ParseProperties(Marshal.PtrToStringUTF8(result)!);
        }
        finally
        {
            if (result != 0) Free(result);
            if (failure != 0) Free(failure);
        }
    }

    internal static CameraProperty[] ParseProperties(string json)
    {
        using var doc = JsonDocument.Parse(json);
        List<CameraProperty> result = [];
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var modes = item.GetProperty("modes").EnumerateArray().Select(v => v.GetInt32()).ToArray();
            var choices = modes.Select(mode => new CameraPropertyChoice(mode, mode switch
            {
                0 => "CameraLockedMode",
                1 => "CameraOnceMode",
                2 => "CameraContinuousMode",
                _ => throw new InvalidDataException("Unknown AVFoundation adjustment mode.")
            }, Localize: true)).ToArray();
            if (choices.Length == 0) continue;
            result.Add(new(item.GetProperty("id").GetString()!, modes.Min(), modes.Max(), 1, null,
                item.GetProperty("current").GetInt32(), false, true, false) { Choices = choices });
        }
        return [.. result];
    }
}
