using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class StudioShellLayoutTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1024, false)]
    [InlineData(1179.99, false)]
    [InlineData(1180, true)]
    [InlineData(1920, true)]
    public void InspectorUsesOriginalWinUiDockBoundary(double width, bool docked) =>
        Assert.Equal(docked, StudioShellLayout.CanDockInspector(width));

    [Theory]
    [InlineData(679.99, false, true, true, false, false)]
    [InlineData(680, false, true, true, false, true)]
    [InlineData(759.99, false, true, true, false, true)]
    [InlineData(760, false, true, false, false, true)]
    [InlineData(819.99, false, true, false, false, true)]
    [InlineData(820, false, true, false, true, true)]
    [InlineData(1039.99, false, true, false, true, true)]
    [InlineData(1040, false, false, false, true, true)]
    [InlineData(1040, true, true, false, true, true)]
    [InlineData(1279.99, true, true, false, true, true)]
    [InlineData(1280, true, false, false, true, true)]
    public void FooterRetainsIndependentTransportSummaryAndMeterThresholds(double width, bool rf,
        bool compact, bool narrow, bool summary, bool meter) =>
        Assert.Equal((compact, narrow, summary, meter), StudioShellLayout.Footer(width, rf));
}
