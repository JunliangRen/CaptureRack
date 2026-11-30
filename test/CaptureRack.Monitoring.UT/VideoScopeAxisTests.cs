using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class VideoScopeAxisTests
{
    [Theory]
    [InlineData(8, 255, 16, 32.425, 235)]
    [InlineData(10, 1023, 64, 129.7, 940)]
    public void LumaCodeAndIreUseTheSameBlackSetupAndWhiteLines(int bits, int maximum, int black, double setup, int white)
    {
        var code = new VideoScopeAxis(VideoScopeWaveformMode.Luma, false, bits);
        var ire = code with { Ire = true };
        Assert.True(code.ShowsSetup && code.ShowsCodeReferences);
        Assert.True(ire.ShowsSetup);
        Assert.False(ire.ShowsCodeReferences);
        Assert.Equal((maximum, 0d), code.Tick(4));
        Assert.Equal(((maximum + 1) / 2, .5d), code.Tick(2));
        Assert.Equal((0, 1d), code.Tick(0));
        foreach (var (value, expectedCode) in new[] { (0d, black), (7.5, setup), (100, white) })
        {
            Assert.Equal(expectedCode, code.Reference(value).Value, 6);
            Assert.Equal(value, ire.Reference(value).Value);
            Assert.Equal(1 - expectedCode / maximum, ire.Reference(value).FromTop, 6);
            Assert.Equal(code.Reference(value).FromTop, ire.Reference(value).FromTop);
        }
        for (int i = 0; i <= 4; i++)
        {
            Assert.Equal(i * 25d, ire.Tick(i).Value);
            Assert.Equal(ire.Reference(i * 25d).FromTop, ire.Tick(i).FromTop);
        }
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(10, false)]
    [InlineData(8, true)]
    [InlineData(10, true)]
    public void RgbChannelsUseFullRangeForEitherInputBitDepth(int bits, bool ire)
    {
        var axis = new VideoScopeAxis(VideoScopeWaveformMode.RgbParade, ire, bits);
        double[] expected = ire ? [0, 25, 50, 75, 100] : [0, 64, 128, 192, 255];
        for (int i = 0; i <= 4; i++)
            Assert.Equal((expected[i], 1 - i * .25), axis.Tick(i));
        Assert.False(axis.ShowsCodeReferences);
        Assert.False(axis.ShowsSetup);
    }

    [Fact]
    public void WaitingForInputLeavesCodeRangeUnknownAndRetainsTheIreScale()
    {
        var axis = new VideoScopeAxis(VideoScopeWaveformMode.Luma, false, null);
        Assert.Equal(0d, axis.Tick(0).Value);
        Assert.Null(axis.Tick(4).Value);
        Assert.False(axis.ShowsSetup);
        Assert.False(axis.ShowsCodeReferences);
        Assert.Equal(100d, (axis with { Ire = true }).Tick(4).Value);
    }

    [Fact]
    public void GrayStepsMatchLegalWhiteAndBlackGuidesAndLossClearsThePreviousTraces()
    {
        var frame = new PreviewFrame { Format = CapturePixelFormat.Uyvy };
        frame.Resize(6, 64, 12);
        byte[] row = [128, 16, 128, 16, 128, 128, 128, 128, 128, 235, 128, 235];
        for (int y = 0; y < frame.Height; y++)
            row.CopyTo(frame.Pixels, y * frame.Stride);
        var raster = new VideoScopeRaster(96, 256, 65);
        var renderer = new VideoScopes.Renderer(raster);
        var live = renderer.Analyze(frame, 8, VideoScopeWaveformMode.Luma, PreviewColorMatrix.Bt601, ireScale: true);
        // A 256-row raster represents 8-bit codes one-for-one. Black and white remain legal range on the IRE grid.
        Assert.True(GreenAt(live.LumaWaveform, 96, 8, 239) > 200);
        Assert.True(GreenAt(live.LumaWaveform, 96, 40, 127) > 200);
        Assert.True(GreenAt(live.LumaWaveform, 96, 72, 20) > 200);
        Assert.True(GreenAt(live.Vectorscope, 65, 32, 32) > 200);
        Assert.Equal(0, live.LumaOutsideLegalFraction);

        frame.NoInput = true;
        for (int i = 1; i < frame.Pixels.Length; i += 2)
            frame.Pixels[i] = 16;
        var lost = renderer.Analyze(frame, 8, VideoScopeWaveformMode.Luma, PreviewColorMatrix.Bt601, live, ireScale: true);
        Assert.True(lost.NoInput);
        Assert.Null(lost.LumaOutsideLegalFraction);
        Assert.True(GreenAt(lost.LumaWaveform, 96, 8, 239) > 200);
        Assert.True(GreenAt(lost.LumaWaveform, 96, 40, 127) < 130);
        Assert.True(GreenAt(lost.LumaWaveform, 96, 72, 20) < 130);

        static byte GreenAt(byte[] pixels, int width, int x, int y) => pixels[(y * width + x) * 4 + 1];
    }
}
