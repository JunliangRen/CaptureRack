namespace CaptureRack.Monitoring.Session;

public enum InspectorAction { Toggle, Pin, Close, Dismiss }

/// <summary>Window-width breakpoints in effective pixels used by the desktop studio.</summary>
public static class StudioShellLayout
{
    public static (bool Pinned, bool Overlay) ChangeInspector(bool dockable, bool pinned, bool overlay, InspectorAction action) =>
        action switch
        {
            InspectorAction.Toggle when dockable => (!pinned, false),
            InspectorAction.Toggle => (pinned, !overlay),
            InspectorAction.Pin => (!pinned, pinned),
            InspectorAction.Close => (false, false),
            InspectorAction.Dismiss => (pinned, false),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };

    public static bool CanDockInspector(double width) => width >= 1180;

    public static (bool Compact, bool Narrow, bool Summary, bool AudioMeter) Footer(double width, bool rf) =>
        (width < (rf ? 1280 : 1040), width < 760, width >= 820, width >= 680);
}

public readonly record struct InspectorLayout(bool CanDock, bool Pinned, bool Docked, bool Overlay)
{
    public bool Open => Docked || Overlay;
}

public sealed class StudioInspectorState(bool pinned = true)
{
    public bool Pinned { get; private set; } = pinned;
    public bool Overlay { get; private set; }

    public bool IsOpen(double width) => Overlay || (Pinned && StudioShellLayout.CanDockInspector(width));

    public void Change(double width, InspectorAction action) =>
        (Pinned, Overlay) = StudioShellLayout.ChangeInspector(StudioShellLayout.CanDockInspector(width), Pinned, Overlay, action);

    public InspectorLayout Arrange(double width, bool fullscreen = false)
    {
        bool canDock = StudioShellLayout.CanDockInspector(width);
        bool docked = canDock && Pinned;
        if (docked) Overlay = false;
        return new(canDock, Pinned, docked && !fullscreen, Overlay && !fullscreen);
    }
}
