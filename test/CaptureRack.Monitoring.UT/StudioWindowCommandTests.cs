using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class StudioWindowCommandTests
{
    private readonly StudioPageNavigation navigation = new();
    private readonly List<string> calls = [];
    private readonly StudioWindowCommands commands;
    private bool popup;
    private bool canEnter;
    private bool open;
    private bool transportEnabled;

    public StudioWindowCommandTests()
    {
        commands = new(navigation)
        {
            ShowCapture = () => { calls.Add("capture"); navigation.Select(ActiveAppPage.Capture); },
            BackFromSettings = () => { calls.Add("back"); navigation.Select(navigation.Workspace); },
            PopupOpen = () => popup,
            InspectorOpen = () => open,
            ChangeInspector = action => calls.Add(action.ToString()),
            CanEnterFullscreen = () => canEnter,
            ToggleFullscreen = () => calls.Add("fullscreen"),
            Workspace = new()
            {
                Capabilities = () => WorkspaceCapabilities.DeckLink,
                SelectLayout = layout => calls.Add(layout.ToString()),
                InputReserved = _ => popup,
                CanMute = () => true,
                ToggleSpeaker = () => calls.Add("mute"),
                InvokeTransport = key => { calls.Add(key.ToString()); return transportEnabled; }
            }
        };
    }

    [Theory]
    [InlineData(ActiveAppPage.Capture, true, true, true, "fullscreen")]
    [InlineData(ActiveAppPage.Settings, true, true, false, "fullscreen")]
    [InlineData(ActiveAppPage.Settings, false, true, true, null)]
    [InlineData(ActiveAppPage.Capture, false, true, true, null)]
    [InlineData(ActiveAppPage.Capture, false, false, true, "Dismiss")]
    [InlineData(ActiveAppPage.Capture, false, false, false, null)]
    [InlineData(ActiveAppPage.QcCenter, false, false, true, null)]
    [InlineData(ActiveAppPage.Settings, false, false, true, "back")]
    public void EscapeHonoursNativePriority(ActiveAppPage page, bool fullscreen, bool popupOpen, bool overlay, string? action)
    {
        popup = popupOpen;
        navigation.Select(page);
        Assert.Equal(action != null, commands.TryInvoke(StudioShortcut.Escape, fullscreen, overlay));
        if (action == null) Assert.Empty(calls);
        else Assert.Equal(action, Assert.Single(calls));
    }

    [Theory]
    [InlineData(ActiveAppPage.Capture)]
    [InlineData(ActiveAppPage.QcCenter)]
    public void EscapeReturnsToTheWorkspaceThatOpenedSettings(ActiveAppPage workspace)
    {
        navigation.Select(workspace);
        navigation.Select(ActiveAppPage.Settings);
        Assert.True(commands.TryInvoke(StudioShortcut.Escape, false, true));
        Assert.Equal(workspace, navigation.Current);
        Assert.Equal("back", Assert.Single(calls));
    }

    [Theory]
    [InlineData(ActiveAppPage.Capture, true, true, true)]
    [InlineData(ActiveAppPage.Capture, false, true, false)]
    [InlineData(ActiveAppPage.Capture, true, false, false)]
    [InlineData(ActiveAppPage.QcCenter, true, true, false)]
    [InlineData(ActiveAppPage.Settings, true, true, false)]
    public void FullscreenGuardsEntryButCanAlwaysExit(ActiveAppPage page, bool available, bool picture, bool enters)
    {
        navigation.Select(page);
        canEnter = picture;
        Assert.Equal(enters, commands.TryInvoke(StudioShortcut.Fullscreen, false, true, available));
        Assert.Equal(enters ? 1 : 0, calls.Count);
        calls.Clear();
        Assert.True(commands.TryInvoke(StudioShortcut.Fullscreen, true, false, available));
        Assert.Equal("fullscreen", Assert.Single(calls));
    }

    [Theory]
    [InlineData(ActiveAppPage.Capture)]
    [InlineData(ActiveAppPage.QcCenter)]
    [InlineData(ActiveAppPage.Settings)]
    public void InspectorShortcutAndHeaderRouteToCaptureEvenOnAnUnavailableSource(ActiveAppPage page)
    {
        navigation.Select(page);
        Assert.False(commands.TryInvoke(StudioShortcut.Inspector, true, false));
        Assert.Empty(calls);
        Assert.True(commands.TryInvoke(StudioShortcut.Inspector, false, false, false));
        Assert.Equal(ActiveAppPage.Capture, navigation.Current);
        string[] expected = page == ActiveAppPage.Capture ? ["Toggle"] : ["capture", "Toggle"];
        Assert.Equal(expected, calls);
        navigation.Select(page);
        calls.Clear();
        commands.ToggleInspector();
        Assert.Equal(expected, calls);
    }

    [Theory]
    [InlineData(ActiveAppPage.Settings, true)]
    [InlineData(ActiveAppPage.Settings, false)]
    [InlineData(ActiveAppPage.QcCenter, true)]
    [InlineData(ActiveAppPage.QcCenter, false)]
    public void FooterNeverClosesAnOpenInspector(ActiveAppPage page, bool alreadyOpen)
    {
        open = alreadyOpen;
        navigation.Select(page);
        commands.OpenInspector();
        Assert.Equal(ActiveAppPage.Capture, navigation.Current);
        string[] expected = alreadyOpen ? ["capture"] : ["capture", "Toggle"];
        Assert.Equal(expected, calls);
        open = true;
        calls.Clear();
        commands.OpenInspector();
        Assert.Empty(calls);
    }

    [Theory]
    [InlineData(StudioShortcut.Preview)]
    [InlineData(StudioShortcut.Record)]
    [InlineData(StudioShortcut.PlayPause)]
    [InlineData(StudioShortcut.PreviousField)]
    [InlineData(StudioShortcut.NextField)]
    [InlineData(StudioShortcut.OpenFile)]
    public void TransportFollowsCurrentPageAndPropagatesRejection(StudioShortcut key)
    {
        foreach (var page in new[] { ActiveAppPage.Settings, ActiveAppPage.QcCenter })
        {
            navigation.Select(page);
            Assert.False(commands.TryInvoke(key, false, false));
        }
        navigation.Select(ActiveAppPage.Capture);
        Assert.False(commands.TryInvoke(key, false, false, false));
        Assert.Empty(calls);
        Assert.False(commands.TryInvoke(key, false, false));
        Assert.Equal(key.ToString(), Assert.Single(calls));
        calls.Clear();
        transportEnabled = true;
        Assert.True(commands.TryInvoke(key, true, false));
        Assert.Equal(key.ToString(), Assert.Single(calls));
    }
}
