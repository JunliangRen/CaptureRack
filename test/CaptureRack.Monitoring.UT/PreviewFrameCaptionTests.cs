using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public class PreviewFrameCaptionTests
{
    [Theory]
    [InlineData(CapturePixelFormat.Bgra, null, "—")]
    [InlineData(CapturePixelFormat.Uyvy, null, "2vuy")]
    [InlineData(CapturePixelFormat.V210, null, "v210")]
    [InlineData((CapturePixelFormat)0x59555932, null, "YUY2")]
    [InlineData(CapturePixelFormat.Bgra, "NV12", "NV12")]
    [InlineData(CapturePixelFormat.V210, "", "")]
    public void FormatUsesSourceLabelOrNativeFourCc(CapturePixelFormat format, string? source, string expected)
    {
        var frame = new PreviewFrame { Format = format, SignalFormat = source };
        Assert.Equal(expected, PreviewFrameCaption.From(frame, 0).Format);
        if (source == null && format != CapturePixelFormat.Bgra)
            Assert.Equal(expected, DeckLinkCapture.FormatFourCc((uint)format));
    }

    [Theory]
    [InlineData(PreviewScanMode.Unknown, false)]
    [InlineData(PreviewScanMode.Progressive, true)]
    [InlineData(PreviewScanMode.TopFirst, false)]
    [InlineData(PreviewScanMode.BottomFirst, true)]
    [InlineData(PreviewScanMode.ProgressiveSegmented, false)]
    public void SnapshotRetainsSignalGeometryAndDiagnosticsAfterFrameReuse(PreviewScanMode scan, bool noInput)
    {
        var frame = new PreviewFrame
        {
            SignalWidth = 720,
            SignalHeight = 576,
            SignalScanMode = scan,
            NoInput = noInput,
            FilterError = "filter unavailable",
            Format = CapturePixelFormat.Uyvy
        };
        frame.Resize(180, 144, 720);
        long sequence = (long)int.MaxValue + 1;
        var caption = PreviewFrameCaption.From(frame, sequence);
        frame.SignalHeight = 288;
        frame.FilterError = null;
        frame.NoInput = !noInput;
        Assert.Equal(new PreviewFrameCaption(noInput, 720, 576, "2vuy", scan, sequence, "filter unavailable"), caption);
        Assert.Equal(new PreviewFrameCaption(!noInput, 720, 288, "2vuy", scan, 1, null), PreviewFrameCaption.From(frame, 1));
    }
}
