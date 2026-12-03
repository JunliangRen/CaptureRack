namespace CaptureRack.Monitoring.Session;

public static class StudioSplitLayout
{
    public const double DefaultRatio = 0.63;

    public static double Normalize(double ratio) =>
        double.IsFinite(ratio) ? Math.Clamp(ratio, 0.35, 0.82) : DefaultRatio;

    public static double Drag(double ratio, double availableHeight, double delta)
    {
        ratio = Normalize(ratio);
        if (availableHeight <= 100 || !double.IsFinite(availableHeight) || !double.IsFinite(delta)) return ratio;
        double next = Normalize(ratio + delta / availableHeight);
        return Math.Abs(next - ratio) < 0.002 ? ratio : next;
    }
}
