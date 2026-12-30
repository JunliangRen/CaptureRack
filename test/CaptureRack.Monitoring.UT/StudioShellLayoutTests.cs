using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class StudioShellLayoutTests
{
    [Theory]
    [InlineData(0, false, false)]
    [InlineData(619.99, false, false)]
    [InlineData(620, true, false)]
    [InlineData(759, true, false)]
    [InlineData(819.99, true, false)]
    [InlineData(820, true, true)]
    [InlineData(1280, true, true)]
    public void HeaderUsesClientWidthEvenWhenNavigationShrinks(double width, bool brand, bool caption)
    {
        foreach (double navigation in new[] { 192.5, 315, 404 })
            foreach (double inset in new[] { 0, 136, 138.5 })
            {
                var (showBrand, showCaption, _) = StudioShellLayout.Header(width, 12, navigation, 72, inset);
                Assert.Equal(brand, showBrand);
                Assert.Equal(caption, showCaption);
                Assert.Equal(StudioShellLayout.Footer(width, rf: true).Summary, showCaption);
            }
    }

    [Theory]
    [InlineData(580, 138, 0)]
    [InlineData(820, 138, 166)]
    [InlineData(820, 0, 304)]
    [InlineData(1024, 144.5, 363.5)]
    [InlineData(1280, 138, 520)]
    [InlineData(3840, 0, 520)]
    public void CaptionReservesTheMeasuredControlsAndDragRegion(double width, double inset, double expected) =>
        Assert.Equal(expected, StudioShellLayout.Header(width, 12, 300, 72, inset).CaptionLimit);

    [Fact]
    public void CaptionBudgetMatchesNativeAcrossFractionalScalingAndLanguageChanges()
    {
        foreach (double scale in new[] { 1, 1.25, 1.5, 2 })
            foreach (double navigation in new[] { 230, 313.25, 410.5 })
                foreach (double width in new[] { 620, 820, 900.5, 1024, 1440 })
                {
                    double inset = Math.Max(136, 207 / scale);
                    double oldBudget = width - (12 + navigation + 10 + 64 + 8 + inset + 74 + 48);
                    double limit = StudioShellLayout.Header(width, 12, navigation, 72, inset).CaptionLimit;
                    Assert.Equal(Math.Clamp(oldBudget, 0, 520), limit, 6);
                }
    }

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

    [Theory]
    [InlineData(1179, false)]
    [InlineData(1180, true)]
    [InlineData(1181, true)]
    public void ResizingNormalizesTheOverlayAtTheDockBoundary(double width, bool canDock)
    {
        var state = new StudioInspectorState();
        state.Change(1024, InspectorAction.Toggle);
        var layout = state.Arrange(width);
        Assert.Equal(new InspectorLayout(canDock, true, canDock, !canDock), layout);
        Assert.True(layout.Open);
        Assert.Equal(!canDock, state.Arrange(1024).Overlay);
    }

    [Fact]
    public void ReadingInspectorVisibilityPreservesThePendingOverlayUntilLayoutRuns()
    {
        var state = new StudioInspectorState();
        state.Change(1024, InspectorAction.Toggle);
        Assert.True(state.IsOpen(1280));
        Assert.True(state.IsOpen(1024));
        Assert.True(state.Arrange(1280).Docked);
        Assert.False(state.IsOpen(1024));
    }

    [Theory]
    [InlineData(false, 1024, InspectorAction.Toggle)]
    [InlineData(true, 1280, InspectorAction.Pin)]
    [InlineData(false, 1280, InspectorAction.Toggle)]
    [InlineData(true, 1280, InspectorAction.Close)]
    public void FullscreenRestoresThePreviousInspector(bool pinned, double width, InspectorAction action)
    {
        var state = new StudioInspectorState(pinned);
        state.Change(width, action);
        var previous = state.Arrange(width);
        var hidden = state.Arrange(width, fullscreen: true);
        Assert.False(hidden.Open);
        Assert.Equal(previous.Pinned, hidden.Pinned);
        Assert.Equal(previous, state.Arrange(width));
        state.Change(width, InspectorAction.Dismiss);
        Assert.False(state.Arrange(width).Overlay);
    }
}
