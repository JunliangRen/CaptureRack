using CaptureRack.Audio;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

namespace CaptureRack.Camera.MacOS;

public enum CameraAccess { NotDetermined, Restricted, Denied, Authorized }

public sealed record AvCameraMode(uint FormatIndex, uint Subtype, CameraSize Size, FrameInterval? Interval,
    FrameIntervalRange? Range);
public sealed record AvCameraDevice(string Id, string Name, AvCameraMode[] Modes, uint? ActiveFormatIndex,
    FrameInterval? MinimumActiveDuration, FrameInterval? MaximumActiveDuration);
public sealed record AvCameraCatalog(CameraAccess Access, AvCameraDevice[] Devices);

public sealed record AvAudioCatalog(CameraAccess Access, PcmInputDevice[] Devices);

public static partial class AvCamera
{
    private const string Library = "CaptureRackAvCamera";

    [LibraryImport(Library, EntryPoint = "cr_camera_catalog")]
    private static partial nint CopyCatalog();

    [LibraryImport(Library, EntryPoint = "cr_audio_catalog")]
    private static partial nint CopyAudioCatalog();

    [LibraryImport(Library, EntryPoint = "cr_audio_request")]
    private static unsafe partial int RequestAudio(delegate* unmanaged<nint, void> completed, nint context);

    [LibraryImport(Library, EntryPoint = "cr_camera_free")]
    private static partial void Free(nint buffer);

    [LibraryImport(Library, EntryPoint = "cr_camera_request")]
    private static unsafe partial int Request(delegate* unmanaged<nint, void> completed, nint context);

    [SupportedOSPlatform("macos")]
    public static AvCameraCatalog Discover()
    {
        var json = CopyCatalog();
        if (json == 0) throw new IOException("AVFoundation camera discovery failed.");
        try { return Parse(Marshal.PtrToStringUTF8(json)!); }
        finally { Free(json); }
    }

    [SupportedOSPlatform("macos")]
    public static AvAudioCatalog DiscoverAudio()
    {
        var json = CopyAudioCatalog();
        if (json == 0) throw new IOException("AVFoundation audio input discovery failed.");
        try
        {
            using var doc = JsonDocument.Parse(Marshal.PtrToStringUTF8(json)!);
            var root = doc.RootElement;
            var access = (CameraAccess)root.GetProperty("access").GetInt32();
            if (!Enum.IsDefined(access)) throw new InvalidDataException("Unknown microphone authorization state.");
            return new(access, access == CameraAccess.Authorized
                ? root.GetProperty("devices").Deserialize<PcmInputDevice[]>() ?? [] : []);
        }
        finally { Free(json); }
    }

    [SupportedOSPlatform("macos")]
    public static Task RequestAccessAsync(CancellationToken cancellation) => RequestAccess(false, cancellation);

    [SupportedOSPlatform("macos")]
    public static Task RequestMicrophoneAccessAsync(CancellationToken cancellation) => RequestAccess(true, cancellation);

    private static unsafe Task RequestAccess(bool microphone, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = GCHandle.Alloc(done);
        try
        {
            var context = GCHandle.ToIntPtr(handle);
            if ((microphone ? RequestAudio(&OnAccessCompleted, context) : Request(&OnAccessCompleted, context)) == 0)
                throw new InvalidOperationException("Open the CaptureRack application bundle to request capture access.");
        }
        catch { handle.Free(); throw; }
        // The OS may still own its prompt after the inspector closes.
        return done.Task.WaitAsync(cancellation);
    }

    [UnmanagedCallersOnly]
    private static void OnAccessCompleted(nint context)
    {
        var handle = GCHandle.FromIntPtr(context);
        var done = (TaskCompletionSource)handle.Target!;
        handle.Free();
        done.TrySetResult();
    }

    internal static AvCameraCatalog Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var access = (CameraAccess)root.GetProperty("access").GetInt32();
        if (!Enum.IsDefined(access)) throw new InvalidDataException("Unknown camera authorization state.");
        if (access != CameraAccess.Authorized) return new(access, []);
        List<AvCameraDevice> devices = [];
        foreach (var device in root.GetProperty("devices").EnumerateArray())
        {
            var id = device.GetProperty("id").GetString();
            if (string.IsNullOrEmpty(id)) throw new InvalidDataException("Missing camera device ID.");
            var minimum = Duration(device.GetProperty("minDuration"));
            var maximum = Duration(device.GetProperty("maxDuration"));
            var activeIndex = device.GetProperty("active").GetInt32();
            List<AvCameraMode> modes = [];
            foreach (var format in device.GetProperty("formats").EnumerateArray())
            {
                var index = format.GetProperty("index").GetUInt32();
                var subtype = format.GetProperty("subtype").GetUInt32();
                var size = new CameraSize(format.GetProperty("width").GetUInt32(), format.GetProperty("height").GetUInt32());
                if (size.Width == 0 || size.Height == 0) continue;
                var added = modes.Count;
                foreach (var durations in format.GetProperty("ranges").EnumerateArray())
                {
                    if (durations.GetArrayLength() != 2 || Duration(durations[0]) is not { } fastest ||
                        Duration(durations[1]) is not { } slowest || fastest.CompareTo(slowest) > 0) continue;
                    var range = new FrameIntervalRange(fastest, slowest);
                    foreach (var rate in CameraModePresets.Intervals(range, index == activeIndex && minimum == maximum ? minimum : null).Distinct())
                        modes.Add(new(index, subtype, size, rate, range));
                }
                if (modes.Count == added) modes.Add(new(index, subtype, size, null, null));
            }
            devices.Add(new(id, device.GetProperty("name").GetString() ?? id, [.. modes.Distinct()],
                activeIndex < 0 ? null : (uint)activeIndex, minimum, maximum));
        }
        return new(access, [.. devices]);
    }

    private static FrameInterval? Duration(JsonElement duration)
    {
        if (duration.GetArrayLength() != 2 || !duration[0].TryGetInt64(out var value) ||
            !duration[1].TryGetInt32(out var scale) || value <= 0 || scale <= 0) return null;
        long a = value, b = scale;
        while (b != 0) (a, b) = (b, a % b);
        return value / a <= uint.MaxValue ? new FrameInterval((uint)(value / a), (uint)(scale / a)) : null;
    }
}
