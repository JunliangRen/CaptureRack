namespace CaptureRack.Recording;

public sealed class CameraClipNaming
{
    private readonly string tag;
    private readonly IReadOnlyList<string> extensions;
    private readonly bool displayMilliseconds;

    private CameraClipNaming(string backend, string format, IReadOnlyList<string> extensions, bool displayMilliseconds)
    {
        tag = $"{backend}_{format}";
        this.extensions = extensions;
        this.displayMilliseconds = displayMilliseconds;
    }

    public static CameraClipNaming Input(string backend, string? videoTag, int? audioBits,
        IReadOnlyList<string>? extensions)
    {
        string video = string.IsNullOrWhiteSpace(videoTag) ? "Video" : videoTag;
        string pcm = audioBits is > 0 ? $"_{audioBits}bit-PCM" : "";
        return new(backend, video + pcm, extensions is { Count: > 0 } ? extensions : [".mkv"], true);
    }

    // Unix packet recordings have historically identified the input even when transcoding.
    public static CameraClipNaming FromPixelFormat(string backend, string pixelEncoding, RecordingOutput output)
    {
        var extensions = output == RecordingOutput.Native
            ? RecordingEncoding.ContainerExtensionsFor(pixelEncoding == "MJPG", pixelEncoding == "MPEG2")
            : RecordingEncoding.ContainerExtensionsFor(false, output == RecordingOutput.Mpeg2);
        return new(backend, pixelEncoding, extensions, true);
    }

    public static CameraClipNaming Encoded(string backend, RecordingEncoding encoding, int channels) =>
        new(backend, encoding.FileTagForAudioChannels(channels), encoding.OutputExtensions, false);

    public string ContainerOrder => string.Join(" → ", extensions.Select(ext => ext[1..].ToUpperInvariant()));

    public string Preview(string? label)
    {
        string prefix = displayMilliseconds ? RecordingPaths.BuildPrefix(label, null) : RecordingPaths.DisplayPrefix(label);
        return $"{prefix}_{tag}{RecordingPaths.PreviewExtensions(extensions)}";
    }

    private string Stem(string? label, DateTime localTime) => $"{RecordingPaths.BuildPrefix(label, localTime)}_{tag}";

    internal string StagingName(string? label, DateTime localTime) => Stem(label, localTime) + ".mkv";

    // Both writers start with a Matroska path. The final extension depends on container verification.
    public string AvailablePath(string directory, string? label, DateTime localTime)
    {
        var stem = Path.Combine(directory, Stem(label, localTime));
        var candidate = stem;
        for (var suffix = 2; extensions.Any(ext => File.Exists(candidate + ext)) ||
            File.Exists(candidate + ".mkv.partial") || File.Exists(candidate + ".mkv.partial.mkv"); suffix++)
            candidate = $"{stem}_{suffix}";
        return candidate + ".mkv";
    }
}
