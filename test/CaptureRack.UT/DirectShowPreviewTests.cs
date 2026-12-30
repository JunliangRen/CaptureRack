using CaptureRack.DeckLink;
using CaptureRack.DirectShow.Windows.Capture;
using Xunit;

namespace CaptureRack.UT;

public sealed class DirectShowPreviewTests
{
    [Theory]
    [InlineData("YUY2", new byte[] { 16, 128, 235, 128, 16, 128, 235, 128 })]
    [InlineData("NV12", new byte[] { 16, 235, 16, 235, 128, 128 })]
    [InlineData("I420", new byte[] { 16, 235, 16, 235, 128, 128 })]
    [InlineData("UYVY", new byte[] { 128, 16, 128, 235, 128, 16, 128, 235 })]
    public void VideoConversionKeepsBlackAndWhite(string encoding, byte[] input)
    {
        var format = Video(encoding);
        var output = new byte[16];
        Assert.True(DirectShowPreviewVideo.TryConvert(format, encoding, input, output, 2, 2));
        Assert.Equal(new byte[] { 0, 0, 0, 255, 255, 255, 255, 255 }, output[..8]);
        Assert.Equal(output[..8], output[8..]);
        Assert.False(DirectShowPreviewVideo.TryConvert(format, encoding, input.AsSpan(0, input.Length - 1), output, 2, 2));
    }

    [Theory]
    [InlineData("I420", 90, 240)]
    [InlineData("IYUV", 90, 240)]
    [InlineData("YV12", 240, 90)]
    public void PlanarColorBarsPreserveChromaOrder(string encoding, byte first, byte second)
    {
        byte[] output = new byte[16];
        Assert.True(DirectShowPreviewVideo.TryConvert(Video(encoding), encoding,
            [81, 81, 81, 81, first, second], output, 2, 2));
        Assert.Equal(Enumerable.Repeat(new byte[] { 0, 0, 255, 255 }, 4).SelectMany(pixel => pixel), output);
    }

    [Fact]
    public void InfraredPreservesTheFullGrayRange()
    {
        byte[] output = new byte[16];
        Assert.True(DirectShowPreviewVideo.TryConvert(Video("L8_IR"), "L8_IR", [0, 32, 210, 255], output, 2, 2));
        Assert.Equal(new byte[] { 0, 0, 0, 255, 32, 32, 32, 255, 210, 210, 210, 255, 255, 255, 255, 255 }, output);
    }

    [Theory]
    [InlineData("L8_IR")]
    [InlineData("GREY")]
    [InlineData("Y800")]
    [InlineData("L16_IR")]
    public void MonoPreviewUsesTheHighByteAndFillsAllThreeChannels(string tag)
    {
        byte[] source = tag == "L16_IR" ? [0xab, 0x12, 0x32, 0x12, 0xba, 0xcd, 0, 0xff] : [0x12, 0x12, 0xcd, 0xff];
        byte[] output = new byte[16];
        Assert.True(DirectShowPreviewVideo.TryConvert(Video(tag), tag, source, output, 2, 2));
        Assert.Equal(new byte[] { 18, 18, 18, 255, 18, 18, 18, 255, 205, 205, 205, 255, 255, 255, 255, 255 }, output);
        Assert.False(DirectShowPreviewVideo.TryConvert(Video(tag), tag, source.AsSpan(..^1), output, 2, 2));
    }

    [Fact]
    public void Rgb24HonorsBottomUpOrientationAndRowPadding()
    {
        var format = Video("RGB24") with { Width = 1, BitmapTopDown = false };
        byte[] output = new byte[8];
        Assert.True(DirectShowPreviewVideo.TryConvert(format, "RGB24", [1, 2, 3, 0, 4, 5, 6, 0], output, 1, 2));
        Assert.Equal(new byte[] { 4, 5, 6, 255, 1, 2, 3, 255 }, output);
    }

    [Theory]
    [InlineData("RGB24", true, 3)]
    [InlineData("RGB24", false, 3)]
    [InlineData("RGB32", true, 4)]
    [InlineData("RGB32", false, 4)]
    public void PackedRgbPreservesChannelOrderAndRowOrientation(string encoding, bool topDown, int bytesPerPixel)
    {
        // Two different rows expose vertical inversion. A one-pixel DIB row occupies four bytes.
        byte[] first = [0x12, 0x45, 0xb7, 0xcc];
        byte[] second = [0xe3, 0x75, 0x28, 0xdd];
        byte[] source = topDown ? [.. first, .. second] : [.. second, .. first];
        var format = Video(encoding) with { Width = 1, BitmapTopDown = topDown };
        byte[] output = new byte[8];
        Assert.True(DirectShowPreviewVideo.TryConvert(format, encoding, source, output, 1, 2));
        Assert.Equal(new byte[] { 0x12, 0x45, 0xb7, 255, 0xe3, 0x75, 0x28, 255 }, output);
        Assert.False(DirectShowPreviewVideo.TryConvert(format, encoding, source.AsSpan(0, 4 + bytesPerPixel - 1), output, 1, 2));
    }

    [Theory]
    [InlineData("YUY2", 3, 2, 0, 16)]
    [InlineData("UYVY", 4, 2, 24, 20)]
    [InlineData("HDYC", 4, 3, 25, 24)]
    [InlineData("v210", 7, 2, 0, 64)]
    [InlineData("r210", 3, 2, 0, 24)]
    [InlineData("NV12", 4, 4, 48, 44)]
    [InlineData("I420", 4, 4, 48, 46)]
    [InlineData("YV12", 4, 4, 0, 24)]
    [InlineData("Y800", 3, 2, 0, 6)]
    public void RawFirstSampleNeedsAllVisibleRows(string tag, int width, int height, int declared, int required)
    {
        var format = Video(tag) with { Width = width, Height = height, ImageBytes = (uint)declared };
        Assert.False(DirectShowPreviewVideo.HasVideoSample(format, 1));
        Assert.False(DirectShowPreviewVideo.HasVideoSample(format, required - 1));
        Assert.True(DirectShowPreviewVideo.HasVideoSample(format, required));
        Assert.True(DirectShowPreviewVideo.HasVideoSample(format, required + 1));
    }

    [Fact]
    public void SampleCheckUsesRgbSubtypeAndRejectsInvalidPlanarGeometry()
    {
        var dib = Video("") with { Subtype = new Guid("e436eb7d-524f-11ce-9f53-0020af0ba770"), Width = 3 };
        Assert.False(DirectShowPreviewVideo.HasVideoSample(dib, 23));
        Assert.True(DirectShowPreviewVideo.HasVideoSample(dib, 24));
        Assert.False(DirectShowPreviewVideo.HasVideoSample(Video("NV12") with { Width = 3 }, 1024));
        Assert.False(DirectShowPreviewVideo.HasVideoSample(Video("I420") with { Height = 3 }, 1024));
        Assert.False(DirectShowPreviewVideo.HasVideoSample(Video("YUY2") with { ImageBytes = 4000000000u }, 8));
    }

    [Theory]
    [InlineData("MJPG")]
    [InlineData("MPG2")]
    public void EncodedPacketsOnlyReportDelivery(string tag)
    {
        var format = Video(tag) with { ImageBytes = 1000000 };
        Assert.False(DirectShowPreviewVideo.HasVideoSample(format, 0));
        Assert.True(DirectShowPreviewVideo.HasVideoSample(format, 1));
    }

    [Fact]
    public void Pcm24AudioPreservesSignAndTheFirstTwoChannels()
    {
        var format = new DirectShowFormat(0, "1", "Audio", "audio", Guid.Empty, Guid.Empty, Guid.Empty)
        {
            WaveFormatTag = 1, SampleRate = 48000, Channels = 3, BitsPerSample = 24, BlockAlign = 9
        };
        Assert.True(DirectShowPreviewAudio.Supports(format));
        short[] playback = new short[2];
        var peaks = DirectShowPreviewAudio.ReadPeaks(format, [0, 0, 0x80, 0, 0, 0x40, 0, 0, 0], playback);
        Assert.Equal(new short[] { short.MinValue, 16384 }, playback);
        Assert.Equal(1d, peaks.Left, 8);
        Assert.Equal(0.5, peaks.Right);
    }

    [Theory]
    [InlineData("RGB24", 5u, null, false)]
    [InlineData("RGB32", null, 1u, true)]
    [InlineData("NV12", 0u, 5u, false)]
    [InlineData("YUY2", null, null, false)]
    [InlineData("YVYU", 1u, 5u, false)]
    [InlineData("HDYC", 5u, null, false)]
    [InlineData("GREY", null, 0u, false)]
    public void SharedPictureMatchesOriginalConverterAndFeed(string tag, uint? flags, uint? fallback, bool bottomUp)
    {
        var format = Video(tag) with
        {
            InterlaceFlags = flags,
            FallbackInterlaceFlags = fallback,
            BitmapTopDown = !bottomUp,
            ImageBytes = 16,
            FrameInterval100ns = 400000,
            DisplayAspectRatio = 4d / 3
        };
        var input = Enumerable.Range(0, 16).Select(i => (byte)(i * 15)).ToArray();
        var reference = new byte[16];
        Assert.True(DirectShowPreviewVideo.TryConvert(format, tag, input, reference, 2, 2));
        var picture = DirectShowPreviewVideo.Picture(format, tag);
        using var feed = new PreviewFeed { DeinterlaceMode = PreviewDeinterlaceMode.Off };
        Assert.True(picture.TrySubmitRaw(feed, input, format.ImageBytes, bottomUp));
        PreviewFrame? frame = null;
        Assert.True(feed.TryTakeLatest(ref frame));
        Assert.Equal(reference, frame!.Pixels[..16]);
        Assert.Equal(tag, frame.SignalFormat);
        Assert.Equal(4d / 3, frame.DisplayAspectRatio);
        Assert.Equal(System.Diagnostics.Stopwatch.Frequency / 50, frame.FieldDelay);
        Assert.Equal((flags ?? fallback) switch
        {
            5 => PreviewScanMode.TopFirst,
            1 => PreviewScanMode.BottomFirst,
            0 => PreviewScanMode.Progressive,
            _ => PreviewScanMode.Unknown
        }, frame.SignalScanMode);
        Assert.Equal((flags ?? fallback) is 1 or 5, frame.IsInterlaced);
    }

    [Theory]
    [InlineData("MJPG")]
    [InlineData("MJPG_IR")]
    public void DirectShowJpegPreservesReportedOrderWithoutSplittingTheDecodedImage(string tag)
    {
        var video = Video(tag) with { InterlaceFlags = 5, Height = 5 };
        var picture = DirectShowPreviewVideo.Picture(video, tag);
        Assert.Equal(5, picture.Height);
        using var feed = new PreviewFeed();
        var decoded = Enumerable.Repeat((byte)128, 40).ToArray();
        picture.SubmitBgra(feed, decoded);
        PreviewFrame? frame = null;
        Assert.True(feed.TryTakeLatest(ref frame));
        Assert.Equal(PreviewScanMode.TopFirst, frame!.SignalScanMode);
        Assert.False(frame.IsInterlaced);
        Assert.Equal(decoded, frame.Pixels[..40]);
        Assert.Throws<ArgumentException>(() => picture.SubmitBgra(feed, new byte[39]));
        Assert.False(feed.TryTakeLatest(ref frame));
    }

    private static DirectShowFormat Video(string encoding) =>
        new(0, "0", "Capture", "video", Guid.Empty, Guid.Empty, Guid.Empty)
        {
            Width = 2, Height = 2, FourCc = encoding
        };
}
