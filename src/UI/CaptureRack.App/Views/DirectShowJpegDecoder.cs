using CaptureRack.DirectShow.Windows.Capture;
using Windows.Graphics.Imaging;

namespace CaptureRack.App.Views;

internal static class DirectShowJpegDecoder
{
    internal static async Task<byte[]> DecodeAsync(DirectShowSampleSession.RawFrame raw, int width, int height)
    {
        using var data = new MemoryStream(raw.Buffer, 0, raw.Length, writable: false);
        using var stream = data.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.JpegDecoderId, stream);
        var transform = new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        return pixels.DetachPixelData();
    }
}
