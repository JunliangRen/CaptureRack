using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class StudioShortcutTests
{
    [Fact]
    public void LayoutCommandsMatchTheNativeFiveSegments()
    {
        var commands = Enum.GetValues<StudioShortcut>().Where(key => key.Layout().HasValue).ToArray();
        StudioShortcut[] expected = [StudioShortcut.Focus, StudioShortcut.Split, StudioShortcut.Scopes,
            StudioShortcut.Spectrum, StudioShortcut.Events];
        Assert.Equal(expected, commands);
        Assert.Equal(Enum.GetValues<WorkspaceLayoutMode>(), commands.Select(key => key.Layout()!.Value));
    }

    [Theory]
    [InlineData(WorkspaceLayoutMode.Focus, true, false, false, false, false, true)]
    [InlineData(WorkspaceLayoutMode.Split, true, false, false, false, false, true)]
    [InlineData(WorkspaceLayoutMode.Scopes, true, false, false, true, true, false)]
    [InlineData(WorkspaceLayoutMode.Scopes, true, false, true, false, false, true)]
    [InlineData(WorkspaceLayoutMode.Spectrum, true, false, true, false, true, false)]
    [InlineData(WorkspaceLayoutMode.Spectrum, true, false, false, true, false, true)]
    [InlineData(WorkspaceLayoutMode.Events, true, false, true, true, false, false)]
    [InlineData(WorkspaceLayoutMode.Events, true, false, false, false, true, true)]
    [InlineData(WorkspaceLayoutMode.Split, true, true, true, true, true, false)]
    [InlineData(WorkspaceLayoutMode.Focus, false, false, true, true, true, false)]
    public void LayoutShortcutsRespectTheNativePageAndSourceCapabilities(WorkspaceLayoutMode mode,
        bool capture, bool fullscreen, bool scopes, bool spectrum, bool events, bool handled) =>
        Assert.Equal(handled, StudioShortcutPolicy.AllowsLayout(mode, capture, fullscreen,
            WorkspaceCapabilities.TestSignal with
            { SupportsVideoScopes = scopes, SupportsAudioSpectrum = spectrum, SupportsEvents = events }));

    [Theory]
    [InlineData(StudioShortcut.Mute, true, false, false, false, true)]
    [InlineData(StudioShortcut.Mute, false, true, false, false, true)]
    [InlineData(StudioShortcut.Mute, false, false, true, false, false)]
    [InlineData(StudioShortcut.PlayPause, false, false, true, false, false)]
    [InlineData(StudioShortcut.PlayPause, false, false, false, true, true)]
    [InlineData(StudioShortcut.PreviousField, false, false, true, false, true)]
    [InlineData(StudioShortcut.NextField, false, false, true, false, true)]
    [InlineData(StudioShortcut.NextField, false, false, false, false, false)]
    [InlineData(StudioShortcut.Record, false, true, false, false, false)]
    [InlineData(StudioShortcut.OpenFile, true, false, false, false, false)]
    public void FocusedControlKeepsItsNativeKeys(StudioShortcut command, bool popup, bool editing, bool slider, bool button, bool reserved) =>
        Assert.Equal(reserved, command.UsesFocusedInput(popup, editing, slider, button));

    [Theory]
    [InlineData(WorkspaceLayoutMode.Focus, true, true)]
    [InlineData(WorkspaceLayoutMode.Split, true, true)]
    [InlineData(WorkspaceLayoutMode.Focus, false, false)]
    [InlineData(WorkspaceLayoutMode.Scopes, true, false)]
    [InlineData(WorkspaceLayoutMode.Spectrum, true, false)]
    [InlineData(WorkspaceLayoutMode.Events, true, false)]
    public void FullscreenRequiresAVisiblePictureLayout(WorkspaceLayoutMode layout, bool hasPicture, bool allowed) =>
        Assert.Equal(allowed, StudioShortcutPolicy.CanEnterFullscreen(layout, hasPicture));

    [Theory]
    [InlineData(StudioShortcut.PlayPause, true)]
    [InlineData(StudioShortcut.PreviousField, true)]
    [InlineData(StudioShortcut.NextField, true)]
    [InlineData(StudioShortcut.Preview, false)]
    [InlineData(StudioShortcut.Record, false)]
    [InlineData(StudioShortcut.OpenFile, false)]
    public void TransportRechecksFocusAndPropagatesUnavailableActions(StudioShortcut command, bool focusSensitive)
    {
        var host = new ShortcutHost();
        var keys = host.Shortcuts;
        Assert.False(keys.TryInvoke(command, false, false));
        Assert.Empty(host.Actions);
        host.Editing = true;
        Assert.Equal(!focusSensitive, keys.TryInvoke(command, true, false));
        Assert.Equal(focusSensitive ? 0 : 1, host.Actions.Count);
        host.Editing = false;
        host.Actions.Clear();
        Assert.True(keys.TryInvoke(command, true, true));
        Assert.Equal(command, Assert.Single(host.Actions));
        host.TransportAvailable = false;
        Assert.False(keys.TryInvoke(command, true, true));
        Assert.Single(host.Actions);
    }

    [Fact]
    public void MuteRequiresCurrentAudioAndLeavesTextEntryAlone()
    {
        var host = new ShortcutHost();
        var keys = host.Shortcuts;
        Assert.False(keys.TryInvoke(StudioShortcut.Mute, false, false));
        host.HasAudio = false;
        Assert.False(keys.TryInvoke(StudioShortcut.Mute, true, false));
        host.HasAudio = true;
        host.Editing = true;
        Assert.False(keys.TryInvoke(StudioShortcut.Mute, true, true));
        Assert.Equal(0, host.Toggles);
        host.Editing = false;
        Assert.True(keys.TryInvoke(StudioShortcut.Mute, true, true));
        Assert.Equal(1, host.Toggles);
        Assert.Empty(host.Actions);
    }

    [Fact]
    public void LayoutRepeatsFollowSourceChangesWhileWindowCommandsStayWithHost()
    {
        var host = new ShortcutHost();
        var keys = host.Shortcuts;
        foreach (var command in Enum.GetValues<StudioShortcut>().Where(key => key.Layout().HasValue))
        {
            Assert.False(keys.TryInvoke(command, false, false));
            Assert.False(keys.TryInvoke(command, true, true));
            Assert.True(keys.TryInvoke(command, true, false));
        }
        Assert.Equal(Enum.GetValues<WorkspaceLayoutMode>(), host.Layouts);
        host.Source = WorkspaceCapabilities.Rf;
        Assert.False(keys.TryInvoke(StudioShortcut.Scopes, true, false));
        Assert.True(keys.TryInvoke(StudioShortcut.Spectrum, true, false));
        Assert.Equal(WorkspaceLayoutMode.Spectrum, host.Layouts.Last());
        foreach (var command in new[] { StudioShortcut.Fullscreen, StudioShortcut.Escape, StudioShortcut.Inspector })
            Assert.False(keys.TryInvoke(command, true, false));
        Assert.Empty(host.Actions);
        Assert.Equal(0, host.Toggles);
    }

    private sealed class ShortcutHost
    {
        public WorkspaceCapabilities Source { get; set; } = WorkspaceCapabilities.DeckLink;
        public bool HasAudio { get; set; } = true;
        public bool Editing { get; set; }
        public bool TransportAvailable { get; set; } = true;
        public int Toggles { get; private set; }
        public List<StudioShortcut> Actions { get; } = [];
        public List<WorkspaceLayoutMode> Layouts { get; } = [];

        public StudioWorkspaceShortcuts Shortcuts => new()
        {
            Capabilities = () => Source,
            SelectLayout = Layouts.Add,
            CanMute = () => HasAudio,
            ToggleSpeaker = () => Toggles++,
            InputReserved = key => key.UsesFocusedInput(false, Editing, false, false),
            InvokeTransport = key =>
            {
                if (!TransportAvailable) return false;
                Actions.Add(key);
                return true;
            }
        };
    }
}
