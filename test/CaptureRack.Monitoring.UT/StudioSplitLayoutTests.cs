using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public class StudioSplitLayoutTests
{
    [Theory]
    [InlineData(double.NaN, .63)]
    [InlineData(0, .35)]
    [InlineData(.72, .72)]
    [InlineData(1, .82)]
    public void SavedRatioUsesNativeLimits(double saved, double expected) =>
        Assert.Equal(expected, StudioSplitLayout.Normalize(saved));

    [Theory]
    [InlineData(99, 10, .63)]
    [InlineData(100, 50, .63)]
    [InlineData(500, .5, .63)]
    [InlineData(500, 25, .68)]
    [InlineData(500, -1000, .35)]
    [InlineData(500, 1000, .82)]
    [InlineData(500, double.NaN, .63)]
    public void DragMatchesNativeDivider(double height, double movement, double expected) =>
        Assert.Equal(expected, StudioSplitLayout.Drag(.63, height, movement), 9);
}
