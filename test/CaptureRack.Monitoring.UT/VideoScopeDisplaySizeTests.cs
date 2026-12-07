using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class VideoScopeDisplaySizeTests
{
    [Theory]
    [InlineData(256, 128, 192, 80, 1, 256, 128, 81)]
    [InlineData(256, 128, 80, 192, 1.25, 320, 160, 113)]
    [InlineData(0, 128, 100, 100, 2, 512, 288, 209)]
    [InlineData(256, 0, 100, 100, 1, 512, 288, 113)]
    [InlineData(256, 128, 0, 64, 1.5, 384, 192, 401)]
    [InlineData(256, 128, 64, 0, 2, 512, 256, 401)]
    [InlineData(3000, 4000, 2000, 2500, 2, 1536, 1536, 1025)]
    public void RequestsTheNativePixelRasterForEachArrangedPanel(double width, double height,
        double vectorWidth, double vectorHeight, double scale, int wavePixels, int waveRows, int vectorPixels)
    {
        var size = Assert.IsType<VideoScopeDisplaySize>(VideoScopeDisplaySize.FromLayout(width, height, vectorWidth, vectorHeight, scale));
        var raster = VideoScopeRaster.FromDisplay(size.WaveformWidth, size.WaveformHeight, size.VectorSide, size.Scale);
        Assert.Equal(new VideoScopeRaster(wavePixels, waveRows, vectorPixels), raster);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 1)]
    [InlineData(256, 0, 0, 128, 1.5)]
    [InlineData(double.NaN, 128, 0, 0, 1)]
    [InlineData(256, 128, 128, 128, 0)]
    [InlineData(256, 128, 128, 128, double.PositiveInfinity)]
    public void UnarrangedControlsOrUnavailableScaleDoNotReplaceTheLastRaster(double width, double height,
        double vectorWidth, double vectorHeight, double scale) =>
        Assert.Null(VideoScopeDisplaySize.FromLayout(width, height, vectorWidth, vectorHeight, scale));
}
