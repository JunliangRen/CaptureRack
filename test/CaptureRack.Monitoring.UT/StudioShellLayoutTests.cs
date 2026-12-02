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

    [Theory]
    [InlineData(true, true, false, InspectorAction.Toggle, false, false)]
    [InlineData(true, false, true, InspectorAction.Toggle, true, false)]
    [InlineData(false, true, false, InspectorAction.Toggle, true, true)]
    [InlineData(false, true, true, InspectorAction.Toggle, true, false)]
    [InlineData(false, false, false, InspectorAction.Toggle, false, true)]
    [InlineData(true, true, false, InspectorAction.Pin, false, true)]
    [InlineData(true, false, true, InspectorAction.Pin, true, false)]
    [InlineData(true, true, false, InspectorAction.Close, false, false)]
    [InlineData(false, true, true, InspectorAction.Close, false, false)]
    [InlineData(false, true, true, InspectorAction.Dismiss, true, false)]
    [InlineData(false, false, true, InspectorAction.Dismiss, false, false)]
    public void InspectorCommandsPreserveNativeDockAndOverlayTransitions(bool dockable, bool pinned, bool overlay,
        InspectorAction action, bool expectedPin, bool expectedOverlay) =>
        Assert.Equal((expectedPin, expectedOverlay), StudioShellLayout.ChangeInspector(dockable, pinned, overlay, action));
}
