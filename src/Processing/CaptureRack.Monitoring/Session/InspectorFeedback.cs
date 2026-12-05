namespace CaptureRack.Monitoring.Session;

public readonly record struct InspectorFeedback(string? Message, bool Warning)
{
    public static InspectorFeedback Settings(string? error) => new(error, error != null);

    public static InspectorFeedback DeckLink(string? error, bool hasDevice, string? savedDevice,
        bool missingSelection, bool capturing, Func<string, string> localize, IFormatProvider culture)
    {
        if (error != null) return new(error.Length == 0 ? null : error, true);
        if (!hasDevice && savedDevice != null)
            return new(string.Format(culture, localize("MissingDevice"), savedDevice), true);
        if (hasDevice && missingSelection) return new(localize("MissingSelection"), true);
        return new(capturing ? localize("ChangeCapture") : null, !hasDevice);
    }
}
