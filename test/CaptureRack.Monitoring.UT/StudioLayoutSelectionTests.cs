using CaptureRack.App;
using CaptureRack.Core.Settings;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class StudioLayoutSelectionTests
{
    private sealed record Profile : DesktopPreferences;

    [Theory]
    [InlineData("Focus", WorkspaceLayoutMode.Focus)]
    [InlineData("fOcUs", WorkspaceLayoutMode.Focus)]
    [InlineData("Split", WorkspaceLayoutMode.Split)]
    [InlineData("Scopes", WorkspaceLayoutMode.Split)]
    [InlineData("Spectrum", WorkspaceLayoutMode.Split)]
    [InlineData("Events", WorkspaceLayoutMode.Split)]
    [InlineData("0", WorkspaceLayoutMode.Split)]
    [InlineData(null, WorkspaceLayoutMode.Split)]
    public void RestoreUsesTheNativeDefaultWithoutWriting(string? saved, WorkspaceLayoutMode expected)
    {
        var selection = new StudioLayoutSelection();
        selection.Selected += () => Assert.Fail("Restore must not select an instrument.");
        selection.SaveRequested += () => Assert.Fail("Restore must not overwrite the profile.");
        selection.Restore(new Profile { WorkspaceLayout = saved! });
        Assert.Equal(expected, selection.Mode);
        Assert.Equal(expected.ToString(), selection.DefaultTag);
        Assert.Equal(0.63, selection.Ratio);
    }

    [Theory]
    [InlineData(WorkspaceLayoutMode.Focus, "Focus", true)]
    [InlineData(WorkspaceLayoutMode.Split, "Split", true)]
    [InlineData(WorkspaceLayoutMode.Scopes, "Split", false)]
    [InlineData(WorkspaceLayoutMode.Spectrum, "Split", false)]
    [InlineData(WorkspaceLayoutMode.Events, "Split", false)]
    public void SelectingLayoutRefreshesBeforeSavingAndPreservesNativeTabRules(
        WorkspaceLayoutMode mode, string expectedTag, bool persists)
    {
        var selection = new StudioLayoutSelection();
        selection.Restore(new Profile { WorkspaceLayout = "Focus" });
        var calls = new List<string>();
        selection.Selected += () => calls.Add(selection.Mode.ToString());
        selection.SaveRequested += () => calls.Add("save " + selection.DefaultTag);
        selection.Select(mode);
        Assert.Equal(expectedTag, selection.DefaultTag);
        Assert.Equal(persists ? new[] { mode.ToString(), "save " + expectedTag } : [mode.ToString()], calls);
    }

    [Theory]
    [InlineData(-1, 0.35, 0.35)]
    [InlineData(0.73167, 0.73167, 0.732)]
    [InlineData(1, 0.82, 0.82)]
    [InlineData(double.NaN, 0.63, 0.63)]
    [InlineData(double.PositiveInfinity, 0.63, 0.63)]
    public void CommittingDividerDoesNotRestorePreviousLayout(double value, double display, double saved)
    {
        var selection = new StudioLayoutSelection();
        selection.Restore(new Profile { WorkspaceLayout = "Focus" });
        selection.Select(WorkspaceLayoutMode.Split);
        selection.Selected += () => Assert.Fail("Dragging must not change tabs.");
        var writes = new List<Profile>();
        selection.SaveRequested += () => writes.Add(new Profile
        { WorkspaceLayout = selection.DefaultTag, SplitPreviewRatio = selection.SavedRatio });
        selection.CommitRatio(value);
        Assert.Equal(display, selection.Ratio);
        var restored = new StudioLayoutSelection();
        restored.Restore(Assert.Single(writes));
        Assert.Equal(WorkspaceLayoutMode.Split, restored.Mode);
        Assert.Equal(saved, restored.Ratio);
    }

    [Theory]
    [InlineData(SplitSecondaryInstrument.Spectrum)]
    [InlineData(SplitSecondaryInstrument.Events)]
    [InlineData(SplitSecondaryInstrument.Vector)]
    public void SelectingAPanelUpdatesTheWindowOnlyAndNeverWritesTheProfile(SplitSecondaryInstrument panel)
    {
        var selection = new StudioLayoutSelection();
        var notifications = new List<SplitSecondaryInstrument>();
        selection.SaveRequested += () => Assert.Fail("The split instrument is not a saved preference.");
        selection.Selected += () => Assert.Fail("The workspace tab did not change.");
        selection.InstrumentSelected += value =>
        {
            Assert.Equal(selection.SplitInstrument, value);
            notifications.Add(value);
        };
        selection.SelectInstrument(panel);
        selection.SelectInstrument(panel);
        Assert.Equal(new[] { panel, panel }, notifications);
        Assert.Equal(WorkspaceLayoutMode.Split, selection.Mode);
        Assert.Equal(SplitSecondaryInstrument.Vector, new StudioLayoutSelection().SplitInstrument);
    }

    [Theory]
    [InlineData(SplitSecondaryInstrument.Vector, SplitSecondaryInstrument.Vector)]
    [InlineData(SplitSecondaryInstrument.Spectrum, SplitSecondaryInstrument.Spectrum)]
    [InlineData(SplitSecondaryInstrument.Events, SplitSecondaryInstrument.Vector)]
    public void SwitchingInputsUsesTheSamePanelAndRetainsAnUnavailableChoice(
        SplitSecondaryInstrument requested, SplitSecondaryInstrument decodedPanel)
    {
        var selection = new StudioLayoutSelection();
        var signal = new WorkspacePresentation(WorkspaceCapabilities.TestSignal, false, true);
        var raw = new WorkspacePresentation(WorkspaceCapabilities.Rf, true, false);
        var decoded = new WorkspacePresentation(WorkspaceCapabilities.Rf.WithDecodedTracks(true, false), true, false);
        var camera = new WorkspacePresentation(WorkspaceCapabilities.DecodedMedia.WithDecodedTracks(true, false), false, true);
        selection.SelectInstrument(requested);
        Assert.Equal(requested, selection.Arrange(signal).PanelInstrument);
        Assert.Equal(SplitSecondaryInstrument.Spectrum, selection.Arrange(raw).PanelInstrument);
        Assert.False(selection.Arrange(raw).ShowsInstrumentSwitcher);
        Assert.False(decoded.OffersSplitEvents);
        Assert.True(decoded.OffersSplitSpectrum);
        Assert.Equal(decodedPanel, selection.Arrange(decoded).PanelInstrument);
        Assert.False(camera.OffersSplitSpectrum);
        Assert.Equal(SplitSecondaryInstrument.Vector, selection.Arrange(camera).PanelInstrument);
        Assert.Equal(requested, selection.Arrange(signal).PanelInstrument);
        selection.SelectInstrument(SplitSecondaryInstrument.Spectrum);
        Assert.Equal(SplitSecondaryInstrument.Spectrum, selection.Arrange(signal).PanelInstrument);
    }

    [Theory]
    [InlineData(WorkspaceLayoutMode.Scopes, SplitSecondaryInstrument.Vector)]
    [InlineData(WorkspaceLayoutMode.Events, SplitSecondaryInstrument.Events)]
    [InlineData(WorkspaceLayoutMode.Spectrum, SplitSecondaryInstrument.Spectrum)]
    public void InstrumentTabsAndFullscreenNeverOverwriteTheSplitPanel(
        WorkspaceLayoutMode tab, SplitSecondaryInstrument effective)
    {
        var selection = new StudioLayoutSelection();
        var signal = new WorkspacePresentation(WorkspaceCapabilities.TestSignal, false, true);
        selection.SelectInstrument(SplitSecondaryInstrument.Events);
        selection.Select(tab);
        Assert.Equal(effective, selection.Arrange(signal).PanelInstrument);
        Assert.Equal(WorkspaceLayoutMode.Focus, selection.Arrange(signal, fullscreen: true).Mode);
        Assert.Equal(tab, selection.Mode);
        selection.Select(WorkspaceLayoutMode.Split);
        Assert.Equal(SplitSecondaryInstrument.Events, selection.Arrange(signal).PanelInstrument);
    }

    [Fact]
    public void RfFallbackDoesNotReplaceRequestedEventsTab()
    {
        var selection = new StudioLayoutSelection();
        selection.Select(WorkspaceLayoutMode.Events);
        var rf = new WorkspacePresentation(WorkspaceCapabilities.Rf, true, false);
        Assert.Equal(WorkspaceLayoutMode.Split, rf.ResolveLayout(selection.Mode));
        Assert.Equal(WorkspaceLayoutMode.Events, selection.Mode);
    }
}
