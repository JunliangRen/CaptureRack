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
        return Task.FromResult(CaptureRack.Uno.CameraJpegDecoder.Decode(raw.Buffer, raw.Length, width, height));
    }
}
#endif
