using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraPreviewPictureTests
{
    [Theory]
    [InlineData(1920, 1080, PreviewScanMode.Progressive, 1280, 720)]
    [InlineData(1440, 576, PreviewScanMode.TopFirst, 1280, 512)]
    [InlineData(720, 525, PreviewScanMode.BottomFirst, 720, 524)]
    [InlineData(720, 525, PreviewScanMode.Unknown, 720, 525)]
    [InlineData(8, 1, PreviewScanMode.TopFirst, 8, 1)]
    public void PreviewSizePreservesSignalGeometry(int width, int height, PreviewScanMode scan, int w, int h)
    {
        var picture = new CameraPreviewPicture(width, height, "MJPG", scan, 25);
        Assert.Equal((w, h), (picture.Width, picture.Height));
        using var feed = new PreviewFeed { DeinterlaceMode = PreviewDeinterlaceMode.Off };
        var pixels = new byte[w * h * 4];
        pixels[0] = 98;
        picture.SubmitBgra(feed, pixels);
        pixels[0] = 0;
        PreviewFrame? frame = null;
        Assert.True(feed.TryTakeLatest(ref frame));
        Assert.Equal((w, h), (frame!.Width, frame.Height));
        Assert.Equal((width, height), (frame.SignalWidth, frame.SignalHeight));
        Assert.Equal(scan, frame.SignalScanMode);
        Assert.Equal(98, frame.Pixels[0]);
        Assert.Equal(scan is PreviewScanMode.TopFirst or PreviewScanMode.BottomFirst, frame.IsInterlaced);
    }

    [Theory]
    [InlineData(PreviewScanMode.Unknown)]
    [InlineData(PreviewScanMode.Progressive)]
    [InlineData(PreviewScanMode.TopFirst)]
    [InlineData(PreviewScanMode.BottomFirst)]
    public void PaddedRawUsesSourcePitchAndRejectsTruncationWithoutPublishing(PreviewScanMode scan)
    {
        var picture = new CameraPreviewPicture(2, 2, "YUY2", scan, 0);
        byte[] source = [16, 128, 235, 128, 99, 99, 99, 99, 235, 128, 16, 128];
        using var feed = new PreviewFeed { DeinterlaceMode = PreviewDeinterlaceMode.Off };
        PreviewFrame? frame = null;
        Assert.False(picture.TrySubmitRaw(feed, source.AsSpan(0, 11), bytesPerLine: 8));
        Assert.False(picture.TrySubmitRaw(feed, source, bytesPerLine: 3));
        Assert.False(feed.TryTakeLatest(ref frame));
        Assert.True(picture.TrySubmitRaw(feed, source, bytesPerLine: 8));
        Assert.True(feed.TryTakeLatest(ref frame));
        Assert.Equal(new byte[] { 0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0, 0, 0, 255 }, frame!.Pixels[..16]);
        Assert.Equal(scan, frame.SignalScanMode);
    }
}
