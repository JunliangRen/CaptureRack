using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public class StudioPageNavigationTests
{
    [Theory]
    [InlineData(WorkspaceInputKind.Capture, true)]
    [InlineData(WorkspaceInputKind.Media, true)]
    [InlineData(WorkspaceInputKind.RfReceiver, true)]
    [InlineData(WorkspaceInputKind.RfReceiver, false)]
    public void RecordingKeepsItsStopCommandAndLocksEditsAcrossPages(WorkspaceInputKind input, bool preview)
    {
        StudioPageNavigation pages = new();
        var state = new WorkspaceCommandState
        {
            Input = input,
            SettingsReady = true,
            PreviewActive = preview,
            RecordingActive = true,
            PreviewStop = PreviewStopState.Available,
            SupportsRecording = true,
            BackgroundQcPending = true
        };
        foreach (var page in new[] { ActiveAppPage.Capture, ActiveAppPage.QcCenter, ActiveAppPage.Settings })
        {
            pages.Select(page);
            Assert.Equal(page, pages.Current);
            Assert.True(pages.ShowsCaptureFooter(state.RecordingActive));
            Assert.False(state.CanSwitchSource);
            var commands = state.Evaluate();
            Assert.True(commands.Recording.Enabled);
            Assert.False(commands.PreviewOrPlayback.Enabled);
            Assert.False(commands.CanChooseOutput);
            Assert.False(commands.CanCheckFile);
            Assert.True(commands.ShowQcActivity);
        }
        Assert.Equal(ActiveAppPage.QcCenter, pages.Workspace);
    }

    [Theory]
    [InlineData(ActiveAppPage.Capture, true, true)]
    [InlineData(ActiveAppPage.Capture, false, true)]
    [InlineData(ActiveAppPage.QcCenter, true, true)]
    [InlineData(ActiveAppPage.QcCenter, false, true)]
    [InlineData(ActiveAppPage.Settings, true, true)]
    [InlineData(ActiveAppPage.Settings, false, false)]
    public void FooterFollowsTheVisiblePageAndCurrentActivity(ActiveAppPage page, bool active, bool visible)
    {
        StudioPageNavigation pages = new();
        pages.Select(page);
        Assert.Equal(visible, pages.ShowsCaptureFooter(active));
    }

    [Theory]
    [InlineData(ActiveAppPage.Capture)]
    [InlineData(ActiveAppPage.QcCenter)]
    public void OpeningSettingsRepeatedlyKeepsTheReturnWorkspace(ActiveAppPage workspace)
    {
        StudioPageNavigation pages = new();
        Assert.Equal(ActiveAppPage.Capture, pages.Current);
        pages.Select(workspace);
        pages.Select(ActiveAppPage.Settings);
        pages.Select(ActiveAppPage.Settings);
        Assert.Equal(ActiveAppPage.Settings, pages.Current);
        Assert.Equal(workspace, pages.Workspace);
        pages.Select(pages.Workspace);
        Assert.Equal(workspace, pages.Current);
    }

    [Theory]
    [InlineData(ActiveAppPage.Capture, ActiveAppPage.QcCenter)]
    [InlineData(ActiveAppPage.QcCenter, ActiveAppPage.Capture)]
    public void SelectingAnotherWorkspaceFromSettingsBecomesTheNextReturnPage(ActiveAppPage before, ActiveAppPage target)
    {
        StudioPageNavigation pages = new();
        pages.Select(before);
        pages.Select(ActiveAppPage.Settings);
        pages.Select(target);
        Assert.Equal(target, pages.Current);
        pages.Select(ActiveAppPage.Settings);
        Assert.Equal(target, pages.Workspace);
    }
}
