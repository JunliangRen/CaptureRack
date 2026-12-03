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
            CaptureRack.App.WorkspaceCapabilities.TestSignal with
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
}
