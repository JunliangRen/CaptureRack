#if WINDOWS_CAPTURE
using CaptureRack.DirectShow.Windows.Capture;
using SkiaSharp;

namespace CaptureRack.App.Views;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class DirectShowInspectionClient
{
    internal static Task<T> RunAsync<T>(DirectShowInspectionRequest request, CancellationToken cancellation)
    {
        var executable = Environment.ProcessPath ?? throw new FileNotFoundException();
        var assembly = string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? typeof(DirectShowInspectionClient).Assembly.Location : null;
        return DirectShowInspectionProcess.RunAsync<T>(executable, assembly, request, cancellation);
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class DirectShowJpegDecoder
{
    internal static Task<byte[]> DecodeAsync(DirectShowSampleSession.RawFrame raw, int width, int height)
    {
        using var stream = new MemoryStream(raw.Buffer, 0, raw.Length, writable: false);
        using var source = SKBitmap.Decode(stream) ?? throw new InvalidDataException("Unreadable MJPEG frame.");
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var target = new SKBitmap(info);
        using var canvas = new SKCanvas(target);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, SKRect.Create(width, height), new SKSamplingOptions(SKFilterMode.Linear));
        return Task.FromResult(target.Bytes);
    }
}
#endif
