using CaptureRack.DeckLink;

namespace CaptureRack.Monitoring.Video;

/// <summary>Labels and vertical positions on the waveform scale, measured from the top of the plot.</summary>
public readonly record struct VideoScopeAxis(VideoScopeWaveformMode Mode, bool Ire, int? Bits)
{
    public bool ShowsCodeReferences => Mode == VideoScopeWaveformMode.Luma && !Ire && Bits.HasValue;
    public bool ShowsSetup => Mode == VideoScopeWaveformMode.Luma && (Ire || Bits.HasValue);

    // Quarter zero is the bottom of the axis. RGB parade uses full-range RGB on both scales.
    public (double? Value, double FromTop) Tick(int quarter)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(quarter);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quarter, 4);
        var position = 1 - quarter / 4d;
        if (Ire)
        {
            var ire = quarter * 25;
            return (ire, Mode == VideoScopeWaveformMode.Luma ? Reference(ire).FromTop : position);
        }
        if (quarter == 0 || Bits is not int bits)
            return (quarter == 0 ? 0 : null, position);
        var maximum = Mode == VideoScopeWaveformMode.RgbParade ? 255 : (1 << bits) - 1;
        return (quarter == 4 ? maximum : quarter * ((maximum + 1) / 4), position);
    }

    public (double Value, double FromTop) Reference(double ire) =>
        (Ire ? ire : VideoScopes.LumaCodeAtIre(Bits ?? 8, ire), VideoScopes.LumaIreYFraction(Bits ?? 8, ire));
}
