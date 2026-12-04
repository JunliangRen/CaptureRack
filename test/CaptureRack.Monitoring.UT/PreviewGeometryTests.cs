using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class PreviewGeometryTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void ReferenceLayersFollowThePictureAndIndependentOperatorSwitches(bool picture, bool safe, bool crop)
    {
        var ntsc = PreviewGeometry.MeasureGuides(1280, 960, PreviewRaster.Ntsc486Reference);
        Assert.Equal((picture && safe, picture && crop), ntsc.VisibleLayers(picture, safe, crop));
        foreach (var raster in new[] { null, PreviewRaster.Create(768, 625, 16, 40, 4, 9, false),
                     PreviewRaster.Create(640, 480, 0, 0, 0, 0, true) })
        {
            var layout = PreviewGeometry.MeasureGuides(1280, 960, raster);
            Assert.Equal((picture && safe, false), layout.VisibleLayers(picture, safe, crop));
        }
    }

    // The two WinUI surfaces use different padding. Their guides must describe the same source rows.
    [Theory]
    [InlineData(1308, 1000, 14, 14, 20, 1280, 960, 100, 65.82857142857142, 28, 5.485714285714286, 73.14285714285714, 9.142857142857142)]
    [InlineData(1920, 1080, 0, 240, 0, 1440, 1080, 112.5, 74.05714285714286, 31.5, 6.171428571428572, 82.28571428571429, 10.285714285714286)]
    public void FullNtscRasterGuidesMatchWindowAndFullscreen(
        double canvasWidth, double canvasHeight, double padding, double x, double y,
        double width, double height, double left, double top, double right, double bottom,
        double topBand, double bottomBand)
    {
        var raster = PreviewRaster.Create(640, 525, 50, 36, 14, 3, ntscFrame: true);
        var picture = PreviewGeometry.FitSurface(canvasWidth, canvasHeight, 4d / 3, padding);
        Assert.Equal(new PreviewSurfaceBounds(x, y, width, height), picture);

        var guides = PreviewGeometry.MeasureGuides(picture.Width, picture.Height, raster);
        Assert.Equal((40, 5), guides.CropLines);
        Assert.Equal((left, top, right, bottom), guides.ActiveInsets);
        Assert.Equal((topBand, bottomBand), guides.CropHeights);

        // The cross in the middle of the active rectangle lands on the same source point in both views.
        var (activeLeft, activeTop, activeRight, activeBottom) = guides.ActiveInsets;
        Assert.Equal(338, (activeLeft + (width - activeLeft - activeRight) / 2) * 640 / width, 9);
        Assert.Equal(279, (activeTop + (height - activeTop - activeBottom) / 2) * 525 / height, 9);
    }

    [Theory]
    [InlineData(640, 480, 0, 0, 0, 0, true)]     // NTSC active-only raster
    [InlineData(768, 625, 113, 41, 19, 8, false)] // PAL full raster
    [InlineData(768, 576, 0, 0, 0, 0, false)]     // PAL active-only raster
    [InlineData(640, 525, 50, 36, 14, 3, false)]  // geometry alone cannot identify NTSC
    [InlineData(640, 525, 50, 42, 14, 4, true)]   // fewer than 480 active lines
    [InlineData(640, 263, 50, 18, 14, 1, false)]  // single field
    public void ActiveAreaStillPositionsSafeFrameWhenCropIsUnavailable(
        int width, int height, int left, int top, int right, int bottom, bool ntscFrame)
    {
        var raster = PreviewRaster.Create(width, height, left, top, right, bottom, ntscFrame);
        var guides = PreviewGeometry.MeasureGuides(width * 2, height * 2, raster);
        Assert.Null(guides.CropLines);
        Assert.Equal((0d, 0d), guides.CropHeights);
        Assert.Equal((2d * left, 2d * top, 2d * right, 2d * bottom), guides.ActiveInsets);
    }

    [Theory]
    [InlineData(486, 4, 2)]
    [InlineData(1080, 8.88888888888889, 4.444444444444445)]
    [InlineData(100, 2, 1)]
    public void StandardNtscReferenceBandsKeepMinimumVisibleThickness(double height, double top, double bottom)
    {
        var guides = PreviewGeometry.MeasureGuides(720, height, PreviewRaster.Ntsc486Reference);
        Assert.Equal((4, 2), guides.CropLines);
        Assert.Equal((top, bottom), guides.CropHeights);
        Assert.Equal((0d, 0d, 0d, 0d), guides.ActiveInsets);
    }

    [Fact]
    public void RecordedRfCropHasNoMinimumThicknessAndMissingRfMetadataHasNoReferenceBands()
    {
        var raster = PreviewRaster.Create(640, 486, 0, 0, 0, 0, ntscFrame: true);
        var guides = PreviewGeometry.MeasureGuides(100, 100, raster);
        Assert.Equal((4, 2), guides.CropLines);
        Assert.Equal(0.8230452674897119, guides.CropHeights.Top, 12);
        Assert.Equal(0.41152263374485596, guides.CropHeights.Bottom, 12);

        Assert.Equal(default, PreviewGeometry.MeasureGuides(100, 100, null));
    }

    [Fact]
    public void OverflowingCropHeightsAndMissingRasterAreNotDrawable()
    {
        var huge = PreviewGeometry.MeasureGuides(1, double.MaxValue, PreviewRaster.Ntsc486Reference);
        Assert.Equal((4, 2), huge.CropLines);
        Assert.False(huge.CanDrawCrop);
        Assert.False(PreviewGeometry.MeasureGuides(640, 525, null).CanDrawCrop);
        Assert.True(PreviewGeometry.MeasureGuides(720, 486, PreviewRaster.Ntsc486Reference).CanDrawCrop);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void UnsizedRfSurfaceRetainsDrawnBandsWhileStandardReferenceClearsThem(double height)
    {
        var rf = PreviewRaster.Create(640, 525, 50, 36, 14, 3, ntscFrame: true);
        Assert.False(PreviewGeometry.MeasureGuides(640, height, rf).CanDrawCrop);
        var reference = PreviewGeometry.MeasureGuides(720, height, PreviewRaster.Ntsc486Reference);
        Assert.True(reference.CanDrawCrop);
        Assert.Equal((0d, 0d), reference.CropHeights);
    }

    [Theory]
    [InlineData(PreviewAspectMode.Auto, 720, 576, 0, 4, 3)]
    [InlineData(PreviewAspectMode.Auto, 1920, 1080, 0, 16, 9)]
    [InlineData(PreviewAspectMode.Auto, 640, 525, 1.5, 3, 2)]
    [InlineData(PreviewAspectMode.Auto, 0, 0, 0, 4, 3)]
    [InlineData(PreviewAspectMode.Square1x1, 640, 525, 1.5, 640, 525)]
    [InlineData(PreviewAspectMode.Square1x1, 0, 0, 1.5, 720, 486)]
    [InlineData(PreviewAspectMode.Ratio4x3, 1920, 1080, 1.5, 4, 3)]
    [InlineData(PreviewAspectMode.Ratio16x9, 720, 486, 1.5, 16, 9)]
    public void AspectModeRespectsMetadataAndSdDefaults(PreviewAspectMode mode, int width, int height,
        double decodedAspect, double numerator, double denominator)
    {
        Assert.Equal(numerator / denominator, PreviewGeometry.DisplayAspectRatio(mode, width, height, decodedAspect), 12);
    }

    [Theory]
    [InlineData(double.NaN, 1, 0)]
    [InlineData(1, double.PositiveInfinity, 0)]
    [InlineData(0, 100, 0)]
    [InlineData(100, -1, 0)]
    [InlineData(100, 20, 10)]
    public void InvalidOrFullyPaddedSurfaceIsEmpty(double width, double height, double padding)
    {
        Assert.Equal(default, PreviewGeometry.FitSurface(width, height, 1, padding));
    }

    [Theory]
    [InlineData(double.NaN, double.PositiveInfinity)]
    [InlineData(-1, -14)]
    public void InvalidAspectOrPaddingUsesExistingFallback(double aspect, double padding)
    {
        Assert.Equal(new PreviewSurfaceBounds(240, 0, 1440, 1080), PreviewGeometry.FitSurface(1920, 1080, aspect, padding));
    }
}
