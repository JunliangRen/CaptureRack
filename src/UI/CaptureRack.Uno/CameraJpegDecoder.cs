using SkiaSharp;

namespace CaptureRack.Uno;

internal static class CameraJpegDecoder
{
    internal static byte[] Decode(byte[] buffer, int length, int width, int height)
    {
        using var stream = new MemoryStream(buffer, 0, length, writable: false);
        using var source = SKBitmap.Decode(stream) ?? throw new InvalidDataException("Unreadable MJPEG frame.");
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var target = new SKBitmap(info);
        using var canvas = new SKCanvas(target);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, SKRect.Create(width, height), new SKSamplingOptions(SKFilterMode.Linear));
        return target.Bytes;
    }
}
