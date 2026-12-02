namespace CaptureRack.Monitoring.Session;

/// <summary>Window-width breakpoints in effective pixels used by the desktop studio.</summary>
public static class StudioShellLayout
{
    public static bool CanDockInspector(double width) => width >= 1180;

    public static (bool Compact, bool Narrow, bool Summary, bool AudioMeter) Footer(double width, bool rf) =>
        (width < (rf ? 1280 : 1040), width < 760, width >= 820, width >= 680);
}
