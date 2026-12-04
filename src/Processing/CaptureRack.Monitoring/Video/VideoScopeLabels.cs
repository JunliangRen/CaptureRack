using System.Globalization;
using CaptureRack.App;
using CaptureRack.DeckLink;

namespace CaptureRack.Monitoring.Video;

public static class VideoScopeLabels
{
    public static (string Description, string AccessibleName) Scale(VideoScopeAxis axis, int? inputBits,
        Func<string, string> label, CultureInfo culture)
    {
        if (axis.Bits is not { } bits || inputBits is not { } input)
            return (label("LumaWaiting"), label("LumaHeading"));
        if (axis.Mode == VideoScopeWaveformMode.RgbParade)
            return (axis.Ire ? "R · G · B · 0–100 IRE" : "R · G · B · 0–255", label("RgbParadeHeading"));
        if (axis.Ire)
            return ($"Y′ 0–100 IRE ({input}-bit)", label("LumaHeading"));

        int maximum = (1 << bits) - 1;
        var description = bits == input
            ? string.Format(culture, label("LumaNative"), maximum, input)
            : string.Format(culture, label("LumaScaled"), maximum, bits, input);
        return (description, string.Format(culture, label("LumaPlotRange"), maximum));
    }

    public static TelemetrySeverity ClassifyExcursion(double? fraction) => fraction switch
    {
        null or <= 0 => TelemetrySeverity.Normal,
        < 0.05 => TelemetrySeverity.Caution,
        _ => TelemetrySeverity.Danger
    };

    public static (string Text, TelemetrySeverity? Severity) Range(VideoScopes? scopes, bool sourceLost,
        Func<string, string> label, CultureInfo culture)
    {
        if (sourceLost || scopes?.NoInput == true)
            return (label("ScopeNoInput"), TelemetrySeverity.Caution);
        if (scopes?.LumaOutsideLegalFraction is not { } fraction)
            return (label("ScopeWaiting"), null);
        return (string.Format(culture, label("ScopeLumaOutOfRange"), fraction), ClassifyExcursion(fraction));
    }
}
