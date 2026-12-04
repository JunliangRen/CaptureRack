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

    private DeckLinkClip(PreviewRecorder recorder, string path, DateTimeOffset started,
        (string Device, string Driver, string Video, string Audio) source) =>
        (this.recorder, TargetPath, this.started, this.source) = (recorder, path, started, source);

    public string TargetPath { get; }

    public static string VideoTag(CapturePixelFormat format) =>
        format == CapturePixelFormat.Uyvy ? "8bit-Uncompressed" : "10bit-Uncompressed";

    public static string AudioTag(CaptureAudioFormat format, uint channels)
    {
        var bits = format == CaptureAudioFormat.Pcm32 ? "32bit" : "16bit";
        return channels > 2 ? $"{bits}-{channels}ch-PCM" : $"{bits}-PCM";
    }

    public static DeckLinkClip Start(PreviewRecorder recorder, string directory, string label, DateTime localTime,
        CapturePixelFormat pixel, CaptureAudioFormat audio, uint channels, RecordingEncoding encoding,
        (string Device, string Driver, string Video, string Audio) source)
    {
        var path = encoding.IsSoftware
            ? Path.Combine(directory, $"{RecordingPaths.BuildPrefix(label, localTime)}_{encoding.FileTagForAudioChannels((int)channels)}.mkv")
            : RecordingPaths.BuildMovPath(directory, label, localTime, VideoTag(pixel), AudioTag(audio, channels));
        return new(recorder, path, recorder.Start(path, audio, encoding), source);
    }

    public (string Path, QcCaptureLog Capture) Finish(DateTimeOffset stopped, string? error = null)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0)
            throw new InvalidOperationException("This clip has already been finalized.");
        var stats = recorder.Finish(error);
        var capture = CaptureQcLog.Create(stats, started, stopped, source.Device, source.Driver, source.Video, source.Audio, error);
        return (stats.Recording!.Path, capture);
    }
}
