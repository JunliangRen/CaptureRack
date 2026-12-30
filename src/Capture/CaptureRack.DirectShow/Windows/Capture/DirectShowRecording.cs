using CaptureRack.Core;
using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Recording.Matroska;

namespace CaptureRack.DirectShow.Windows.Capture;

public sealed class DirectShowRecording
{
    private readonly CameraPacketRecording writer;
    private DirectShowRecording(CameraPacketRecording writer) => this.writer = writer;
    public string Path => writer.Path;
    public string PartialPath => writer.PartialPath;
    public Task<string> Completion => writer.Completion;
    public string? ReportError => writer.ReportError;
    public long RejectedPackets => writer.RejectedPackets;
    public void Accept(bool isVideo, CaptureSample sample) => writer.Accept(isVideo, sample);
    public void Complete(Exception? error = null) => writer.Complete(error);

    internal Task<CameraClipResult> ObserveAsync(RecordingEncoding profile, Exception? firstError) =>
        CameraClipResult.ObserveAsync(writer, profile, firstError);

    private static NativeCaptureFormat Describe(DirectShowFormat format) =>
        new(format.PinName, format.IsMpeg2Video ? "MPEG2" : DirectShowPreviewVideo.Encoding(format)
            ?? (format.IsPcm ? "PCM" : format.Description), format.Subtype,
            format.Width, format.Height, format.FrameInterval100ns, format.FieldOrder,
            format.SampleRate, format.Channels, format.BitsPerSample)
        { InputConnector = format.InputConnector };

    public static bool Supports(DirectShowFormat video, DirectShowFormat? audio) =>
        (DirectShowPreviewVideo.Encoding(video) is not null || video.IsMpeg2Video && video.Width > 0 && video.Height > 0)
        && video.FrameInterval100ns is > 0
        && (audio is null || audio.IsPcm && audio.BitsPerSample is 8 or 16 or 24 or 32
            && audio.BlockAlign == audio.Channels * (audio.BitsPerSample / 8));

    public static string[] OutputExtensions(DirectShowFormat video) =>
        NativeRecordingContainer.Extensions(IsCompressed(video), video.IsMpeg2Video);

    private static bool IsCompressed(DirectShowFormat video) =>
        video.IsMpeg2Video || DirectShowPreviewVideo.Encoding(video) is { } encoding && DirectShowPreviewVideo.IsJpeg(encoding);

    public static DirectShowRecording Start(string path, DirectShowFormat video, DirectShowFormat? audio,
        (string? FfmpegPath, string? FfprobePath) tools = default,
        string? device = null, Action<NativeContainerAttempt>? reportProgress = null, RecordingEncoding? encoding = null)
    {
        if (!Supports(video, audio) || video.BitmapHeaderBase64 is not { } metadata)
            throw new NotSupportedException("The negotiated DirectShow format has no native recording mapping.");
        var bitmap = Convert.FromBase64String(metadata);
        // IR aliases are private DirectShow subtypes. Give the identical payload a standard decoder tag.
        var tag = video.InfraredEncoding switch
        {
            "L8_IR" => "Y800"u8,
            "MJPG_IR" => "MJPG"u8,
            _ => default
        };
        if (!tag.IsEmpty)
            tag.CopyTo(bitmap.AsSpan(16, 4));

        uint? order = video.FieldOrder switch { "progressive" => 0, "top-first" => 1, "bottom-first" => 6, _ => null };
        // Matroska's uncompressed mapping uses a raw pixel tag for little-endian 16-bit grayscale.
        byte[]? colourSpace = video.InfraredEncoding == "L16_IR" ? [(byte)'Y', (byte)'1', 0, 16] : null;
        var videoTrack = new NativeVideoTrack(bitmap, video.Width!.Value, video.Height!.Value,
            video.FrameInterval100ns!.Value, order, colourSpace, video.IsMpeg2Video);
        var audioTrack = audio is null ? null : new NativePcmTrack(audio.SampleRate!.Value,
            audio.Channels!.Value, audio.BitsPerSample!.Value, audio.BlockAlign!.Value);
        return new(CameraPacketRecording.Start(path, videoTrack, audioTrack, Describe(video),
            audio is null ? null : Describe(audio), IsCompressed(video), "DirectShow", tools, device, reportProgress, encoding));
    }
}
