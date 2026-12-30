using System.Buffers;
using CaptureRack.DeckLink;

namespace CaptureRack.Monitoring.Video;

/// <summary>One camera picture, with the source geometry kept separate from its preview raster.</summary>
public readonly struct CameraPreviewPicture
{
    public int Width { get; }
    public int Height { get; }
    private readonly int sourceWidth;
    private readonly int sourceHeight;
    private readonly string encoding;
    private readonly PreviewScanMode scan;
    private readonly bool? topFirst;
    private readonly double framesPerSecond;
    private readonly double aspectRatio;

    public CameraPreviewPicture(int sourceWidth, int sourceHeight, string encoding, PreviewScanMode scan,
        double framesPerSecond, double aspectRatio = 0, bool separateFields = true)
    {
        this.sourceWidth = sourceWidth;
        this.sourceHeight = sourceHeight;
        this.encoding = encoding;
        this.scan = scan;
        this.framesPerSecond = framesPerSecond;
        this.aspectRatio = aspectRatio;
        topFirst = separateFields ? scan switch
        {
            PreviewScanMode.TopFirst => true,
            PreviewScanMode.BottomFirst => false,
            _ => null
        } : null;
        var (width, height) = CameraPreviewPixels.DisplaySize(sourceWidth, sourceHeight);
        Width = width;
        Height = topFirst.HasValue && height > 1 ? height & ~1 : height;
    }

    public void SubmitBgra(PreviewFeed feed, ReadOnlySpan<byte> pixels) =>
        feed.SubmitDecodedFrame(pixels, Width, Height, topFirst, framesPerSecond, sourceWidth, sourceHeight,
            aspectRatio, encoding, scan);

    public bool TrySubmitRaw(PreviewFeed feed, ReadOnlySpan<byte> source, uint? imageBytes = null,
        bool bitmapBottomUp = false, int? bytesPerLine = null)
    {
        int length = checked(Width * Height * 4);
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            var pixels = buffer.AsSpan(0, length);
            if (!CameraPreviewPixels.TryConvert(sourceWidth, sourceHeight, imageBytes, bitmapBottomUp, topFirst.HasValue,
                encoding, source, pixels, Width, Height, bytesPerLine))
                return false;
            SubmitBgra(feed, pixels);
            return true;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
