using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;

namespace CaptureRack.DirectShow.Windows.Capture;

public static class DirectShowPreviewVideo
{
    private static readonly Guid Rgb24 = new("e436eb7d-524f-11ce-9f53-0020af0ba770");
    private static readonly Guid Rgb32 = new("e436eb7e-524f-11ce-9f53-0020af0ba770");
    private static readonly Guid Argb32 = new("773c9ac0-3274-11d0-b724-00aa006c1a01");

    public static string? Encoding(DirectShowFormat format)
    {
        if (format.Kind != "video" || format.Width is not (> 0 and <= 8192) || format.Height is not (> 0 and <= 8192))
            return null;
        return format.InfraredEncoding ?? (format.FourCc switch
        {
            "YUY2" or "UYVY" or "HDYC" or "YVYU" or "NV12" or "I420" or "IYUV" or "YV12" or
            "v210" or "r210" or "MJPG" or "Y800" or "GREY" => format.FourCc,
            _ when format.Subtype == Rgb24 => "RGB24",
            _ when format.Subtype == Rgb32 || format.Subtype == Argb32 => "RGB32",
            _ => null
        });
    }

    public static bool IsJpeg(string encoding) => encoding is "MJPG" or "MJPG_IR";

    internal static bool HasVideoSample(DirectShowFormat format, int count)
    {
        if (format.IsMpeg2Video) return count > 0;
        var encoding = Encoding(format);
        return encoding != null && (IsJpeg(encoding) ? count > 0 :
            CameraPreviewPixels.HasCompleteRawFrame(format.Width!.Value, format.Height!.Value, encoding, format.ImageBytes, count));
    }

    internal static CameraPreviewPicture Picture(DirectShowFormat video, string encoding) =>
        new(video.Width!.Value, video.Height!.Value, encoding, video.FieldOrder switch
        {
            "top-first" => PreviewScanMode.TopFirst,
            "bottom-first" => PreviewScanMode.BottomFirst,
            "progressive" => PreviewScanMode.Progressive,
            _ => PreviewScanMode.Unknown
        }, video.FramesPerSecond ?? 0, video.DisplayAspectRatio ?? 0,
            // DirectShow JPEG output is already a complete image. Keep the input scan in the caption.
            separateFields: !IsJpeg(encoding));

    public static (int Width, int Height) DisplaySize(int width, int height) =>
        CameraPreviewPixels.DisplaySize(width, height);

    public static bool TryConvert(DirectShowFormat format, string encoding, ReadOnlySpan<byte> source,
        Span<byte> bgra, int outputWidth, int outputHeight) =>
        format.Width is { } width && format.Height is { } height &&
        CameraPreviewPixels.TryConvert(width, height, format.ImageBytes, format.BitmapTopDown == false,
            (format.EffectiveInterlaceFlags & 1) == 1, encoding, source, bgra, outputWidth, outputHeight);
}
