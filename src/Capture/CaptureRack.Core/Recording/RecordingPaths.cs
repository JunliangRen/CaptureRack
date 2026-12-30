using System.Globalization;

namespace CaptureRack.Recording;

public static class RecordingPaths
{
    // All three desktop hosts produce names that can also be stored on Windows.
    private const string InvalidChars = """<>:"/\|?*""";

    public static bool IsOutputFolder(string path) => Path.IsPathFullyQualified(path) && !path.Contains('\0');

    // The inspector only checks the path. Create it when a recording actually starts.
    public static string? PrepareOutputFolder(string path) =>
        IsOutputFolder(path) ? Directory.CreateDirectory(path).FullName : null;

    public static bool IsCameraOutputFolder(string path) => IsOutputFolder(path);
    public static string? PrepareCameraOutputFolder(string path) => PrepareOutputFolder(path);

    public static string BuildDirectShowPreviewName(string? rawLabel, string? videoTag, int? audioBitsPerSample,
        IReadOnlyList<string>? outputExtensions)
    {
        var prefix = BuildPrefix(rawLabel, localTime: null, "CaptureRack");
        var video = string.IsNullOrWhiteSpace(videoTag) ? "Video" : videoTag;
        var audio = audioBitsPerSample is > 0 ? $"_{audioBitsPerSample}bit-PCM" : "";
        return $"{prefix}_DirectShow_{video}{audio}{PreviewExtensions(outputExtensions)}";
    }

    public static string PreviewExtensions(IReadOnlyList<string>? outputExtensions)
    {
        var ext = outputExtensions is { Count: > 0 }
            ? outputExtensions[0]
            : ".mkv";
        var suffix = outputExtensions is { Count: > 1 }
            ? $" ({string.Join(" / ", outputExtensions)})"
            : "";
        return ext + suffix;
    }

    public static string SanitizeLabel(string? rawLabel)
    {
        if (string.IsNullOrWhiteSpace(rawLabel))
            return "";

        var chars = rawLabel.Trim().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (InvalidChars.Contains(chars[i]) || char.IsControl(chars[i]))
                chars[i] = '_';
        }
        var cleaned = new string(chars).Trim(' ', '.', '_');
        if (cleaned.Length > 48)
            cleaned = cleaned[..48].TrimEnd(' ', '.', '_');
        return cleaned;
    }

    public static string BuildPrefix(string? rawLabel, DateTime? localTime, string capturePrefix = "CaptureRack")
    {
        var timestamp = localTime?.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture)
            ?? "YYYYMMDD_HHmmss_fff";
        return WithTimestamp(rawLabel, capturePrefix, timestamp);
    }

    public static string DisplayPrefix(string? rawLabel) => WithTimestamp(rawLabel, "CaptureRack", "YYYYMMDD_HHmmss");

    public static string TestSignalLabel(string? rawLabel) =>
        SanitizeLabel(rawLabel) is { Length: > 0 } reel ? $"TestSignal_{reel}" : "TestSignal";

    private static string WithTimestamp(string? rawLabel, string capturePrefix, string timestamp)
    {
        var label = SanitizeLabel(rawLabel);
        return label.Length == 0 ? $"{capturePrefix}_{timestamp}" : $"{label}_{capturePrefix}_{timestamp}";
    }

    // The software encoder stages MKV, then publishes the first verified container.
    public static string VideoClipName(string? label, DateTime? localTime, RecordingEncoding encoding,
        int channels, string videoTag, string audioTag)
    {
        string prefix = localTime.HasValue ? BuildPrefix(label, localTime) : DisplayPrefix(label);
        if (encoding.IsSoftware)
        {
            string extension = localTime.HasValue ? ".mkv" : PreviewExtensions(encoding.OutputExtensions);
            return $"{prefix}_{encoding.FileTagForAudioChannels(channels)}{extension}";
        }
        return MovName(prefix, videoTag, audioTag);
    }

    public static string CameraClipName(string? label, DateTime? localTime, string backend, string pixelEncoding, bool software) =>
        CameraClipName(label, localTime, backend, pixelEncoding, software ? RecordingOutput.Ffv1 : RecordingOutput.Native);

    public static string CameraClipName(string? label, DateTime? localTime, string backend, string pixelEncoding, RecordingOutput output)
    {
        var extensions = output == RecordingOutput.Native
            ? RecordingEncoding.ContainerExtensionsFor(pixelEncoding == "MJPG", pixelEncoding == "MPEG2")
            : RecordingEncoding.ContainerExtensionsFor(false, output == RecordingOutput.Mpeg2);
        string extension = localTime.HasValue ? ".mkv" : PreviewExtensions(extensions);
        return $"{BuildPrefix(label, localTime)}_{backend}_{pixelEncoding}{extension}";
    }

    private static string MovName(string prefix, string videoTag, string audioTag) => $"{prefix}_{videoTag}_{audioTag}.mov";

    public static string BuildMovPath(string directory, string? rawLabel, DateTime localTime,
        string videoTag, string audioTag, Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;
        var prefix = BuildPrefix(rawLabel, localTime);
        var path = Path.Combine(directory, MovName(prefix, videoTag, audioTag));
        for (var suffix = 2; exists(path); suffix++)
            path = Path.Combine(directory, MovName($"{prefix}_{suffix}", videoTag, audioTag));
        return path;
    }
}
