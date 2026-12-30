using CaptureRack.App;

namespace CaptureRack.Monitoring.Session;

public enum StudioShortcut
{
    Fullscreen, Escape, Preview, Record, Focus, Split, Scopes, Spectrum, Events, Inspector, Mute,
    PlayPause, PreviousField, NextField, OpenFile
}

public static class StudioShortcutPolicy
{
    public static WorkspaceLayoutMode? Layout(this StudioShortcut command) => command switch
    {
        StudioShortcut.Focus => WorkspaceLayoutMode.Focus,
        StudioShortcut.Split => WorkspaceLayoutMode.Split,
        StudioShortcut.Scopes => WorkspaceLayoutMode.Scopes,
        StudioShortcut.Spectrum => WorkspaceLayoutMode.Spectrum,
        StudioShortcut.Events => WorkspaceLayoutMode.Events,
        _ => null
    };

    public static bool CanEnterFullscreen(WorkspaceLayoutMode layout, bool hasPicture) =>
        hasPicture && layout is WorkspaceLayoutMode.Focus or WorkspaceLayoutMode.Split;

    public static bool AllowsLayout(WorkspaceLayoutMode mode, bool capturePage, bool fullscreen,
        WorkspaceCapabilities source)
    {
        if (!capturePage || fullscreen) return false;
        return mode switch
        {
            WorkspaceLayoutMode.Focus or WorkspaceLayoutMode.Split => true,
            WorkspaceLayoutMode.Scopes => source.SupportsVideoScopes,
            WorkspaceLayoutMode.Spectrum => source.SupportsAudioSpectrum,
            WorkspaceLayoutMode.Events => source.SupportsEvents,
            _ => false
        };
    }

    public static bool UsesFocusedInput(this StudioShortcut command, bool popup, bool editing, bool slider, bool button) =>
        command switch
        {
            StudioShortcut.PreviousField or StudioShortcut.NextField => popup || editing || slider,
            StudioShortcut.PlayPause => popup || editing || button,
            StudioShortcut.Mute => popup || editing,
            _ => false
        };
}

/// <summary>Routes a key to the current monitor. Resolve capabilities and focus on every key repeat.</summary>
public sealed class StudioWorkspaceShortcuts
{
    public required Func<WorkspaceCapabilities> Capabilities { get; init; }
    public required Action<WorkspaceLayoutMode> SelectLayout { get; init; }
    public required Func<StudioShortcut, bool> InputReserved { get; init; }
    public required Func<bool> CanMute { get; init; }
    public required Action ToggleSpeaker { get; init; }
    public required Func<StudioShortcut, bool> InvokeTransport { get; init; }

    public bool TryInvoke(StudioShortcut command, bool capture, bool fullscreen)
    {
        if (!capture) return false;
        if (command.Layout() is { } layout)
        {
            if (!StudioShortcutPolicy.AllowsLayout(layout, capture, fullscreen, Capabilities())) return false;
            SelectLayout(layout);
            return true;
        }

        switch (command)
        {
            case StudioShortcut.Mute:
                if (!CanMute() || InputReserved(command)) return false;
                ToggleSpeaker();
                return true;
            case StudioShortcut.PlayPause or StudioShortcut.PreviousField or StudioShortcut.NextField:
                return !InputReserved(command) && InvokeTransport(command);
            case StudioShortcut.Preview or StudioShortcut.Record or StudioShortcut.OpenFile:
                return InvokeTransport(command);
            default:
                return false;
        }
    }
}
