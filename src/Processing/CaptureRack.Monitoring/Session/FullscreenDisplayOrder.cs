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

    // An external preview can outlive the monitor it was using. Cycle back to the
    // operator's display when that happens, even if other monitors are still connected.
    public static (int Index, bool OnStudio) NextPreviewDisplay<T>(IReadOnlyList<T> displays,
        Predicate<T> onStudio, Predicate<T>? onExternal)
    {
        if (displays.Count < 2) return (-1, true);
        int current = -1, studio = -1;
        for (int i = 0; i < displays.Count; ++i)
        {
            if (studio < 0 && onStudio(displays[i])) studio = i;
            if (onExternal?.Invoke(displays[i]) == true) current = i;
        }
        int next = onExternal != null && current < 0 ? Math.Max(0, studio)
            : ((onExternal == null ? studio : current) + 1) % displays.Count;
        return (next, next == studio);
    }
}
