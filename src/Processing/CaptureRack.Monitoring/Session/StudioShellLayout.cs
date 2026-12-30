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

    private const double SourceCaptionWidth = 820;

    public static (bool Brand, bool Caption, double CaptionLimit) Header(double width, double leftPadding,
        double navigationWidth, double actionsWithMargin, double rightInset)
    {
        const double sourceButtonChrome = 74, draggableSpace = 48, sourceSpacing = 10;
        double reserved = leftPadding + navigationWidth + sourceSpacing + actionsWithMargin +
            rightInset + sourceButtonChrome + draggableSpace;
        return (width >= 620, width >= SourceCaptionWidth, Math.Clamp(width - reserved, 0, 520));
    }

    public static (bool Compact, bool Narrow, bool Summary, bool AudioMeter) Footer(double width, bool rf) =>
        (width < (rf ? 1280 : 1040), width < 760, width >= SourceCaptionWidth, width >= 680);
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
