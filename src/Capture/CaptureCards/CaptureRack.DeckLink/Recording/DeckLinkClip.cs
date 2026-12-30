using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.QualityControl;
using CaptureRack.Recording;

namespace CaptureRack.DeckLink;

public sealed class DeckLinkClip
{
    private readonly PreviewRecorder recorder;
    private int finished;
    private readonly DateTimeOffset started;
    private readonly (string Device, string Driver, string Video, string Audio) source;

    private DeckLinkClip(PreviewRecorder recorder, string path, (DateTimeOffset Started, MovRecording Writer) opened,
        (string Device, string Driver, string Video, string Audio) source) =>
        (this.recorder, TargetPath, started, Writer, this.source) = (recorder, path, opened.Started, opened.Writer, source);

    public string TargetPath { get; }
    internal MovRecording Writer { get; }
    /// <summary>After finish, the published media or a retained partial, if any.</summary>
    public string? RetainedPath { get; private set; }

    public static string VideoTag(CapturePixelFormat format) =>
        format == CapturePixelFormat.Uyvy ? "8bit-Uncompressed" : "10bit-Uncompressed";

    public static string AudioTag(CaptureAudioFormat format, uint channels)
    {
        var bits = format == CaptureAudioFormat.Pcm32 ? "32bit" : "16bit";
        return channels > 2 ? $"{bits}-{channels}ch-PCM" : $"{bits}-PCM";
    }

    public static string PreviewName(string label, CapturePixelFormat pixel, CaptureAudioFormat audio,
        uint channels, RecordingEncoding encoding) =>
        RecordingPaths.VideoClipName(label, null, encoding, (int)channels, VideoTag(pixel), AudioTag(audio, channels));

    public static RecordingCapacity NativeCapacity(ulong available, VideoMode? mode, bool automatic,
        CapturePixelFormat pixel, CaptureAudioFormat audio, uint channels) =>
        mode == null
            ? RecordingCapacity.MissingVideoMode(available, automatic)
            : RecordingCapacity.AtRate(available, DeckLinkCapture.EstimateRecordingBytesPerSecond(mode, pixel, audio, channels));

    public static double? EstimateSoftwareRate(RecordingEncoding encoding, VideoMode? mode, CaptureAudioFormat audio, uint channels) =>
        RecordingEncodingRules.EstimateSoftwareBytesPerSecond(encoding.Output, encoding.VideoKbps, channels,
            (uint)audio, encoding.AudioCodec, mode?.Width, mode?.Height, mode is { FrameDuration: > 0 } ? mode.FramesPerSecond : null);

    public static string BuildPath(string directory, string label, DateTime localTime, CapturePixelFormat pixel,
        CaptureAudioFormat audio, uint channels, RecordingEncoding encoding) =>
        encoding.IsSoftware
            ? Path.Combine(directory, RecordingPaths.VideoClipName(label, localTime, encoding, (int)channels, VideoTag(pixel), AudioTag(audio, channels)))
            : RecordingPaths.BuildMovPath(directory, label, localTime, VideoTag(pixel), AudioTag(audio, channels));

    public static DeckLinkClip Start(PreviewRecorder recorder, string directory, string label, DateTime localTime,
        CapturePixelFormat pixel, CaptureAudioFormat audio, uint channels, RecordingEncoding encoding,
        (string Device, string Driver, string Video, string Audio) source)
    {
        var path = BuildPath(directory, label, localTime, pixel, audio, channels, encoding);
        return new(recorder, path, recorder.StartClip(path, audio, encoding), source);
    }

    public (string Path, QcCaptureLog Capture) Finish(DateTimeOffset stopped, string? error = null)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0)
            throw new InvalidOperationException("This clip has already been finalized.");
        CaptureStats stats;
        try { stats = recorder.Finish(error); }
        catch
        {
            // Use this clip's writer even if disconnect detached it before the UI stopped.
            RetainedPath = Writer.RetainedPath;
            throw;
        }
        RetainedPath = stats.Recording!.Path;
        var capture = CaptureQcLog.Create(stats, started, stopped, source.Device, source.Driver, source.Video, source.Audio, error);
        return (RetainedPath, capture);
    }
}
