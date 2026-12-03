namespace CaptureRack.Monitoring.Session;

public static class FullscreenDisplayOrder
{
    public static int NextIndex<T>(IReadOnlyList<T> displays, Predicate<T> isCurrent)
    {
        if (displays.Count < 2) return -1;
        for (int i = 0; i < displays.Count; i++)
            if (isCurrent(displays[i])) return (i + 1) % displays.Count;
        return 0;
    }
}
