namespace CaptureRack.Monitoring.Session;

public sealed class RfFieldHold
{
    private int? savedMode;
    public bool IsTemporary => savedMode.HasValue;

    public int PreferredMode(int selectedMode) => savedMode ?? Math.Max(0, selectedMode);

    public int Step(int selectedMode, int fieldMode)
    {
        if (selectedMode < 2) savedMode ??= Math.Max(0, selectedMode);
        return Math.Clamp(fieldMode, 2, 3);
    }

    public int? Release()
    {
        var restore = savedMode;
        savedMode = null;
        return restore;
    }
}
