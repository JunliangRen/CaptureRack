using VHSDecode.Preview;

namespace CaptureRack.App;

internal static class RfSignalLine
{
    public static ReadOnlySpan<short> CenterRow(PreviewField field, bool full)
    {
        var area = full ? field.RasterRect : field.ActiveVideoRect;
        var samples = field.SignalYuv.Span;
        if (samples.IsEmpty || area.Width <= 0 || area.Height <= 0) return [];
        int start = (area.Y + area.Height / 2) * field.Width + area.X;
        return samples.Slice(start * 3, area.Width * 3);
    }

    public static (double Min, double Max)? Plot(ReadOnlySpan<short> row, int component, Action<double, double> point)
    {
        int width = row.Length / 3;
        if (width == 0) return null;
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        for (int x = 0; x < width; x++)
        {
            double level = Level(row[x * 3 + component], component);
            low = Math.Min(low, level);
            high = Math.Max(high, level);
            point(x * 255d / Math.Max(1, width - 1), PlotY(level, component));
        }
        return (low, high);
    }

    public static bool PlotSwitch(short[]? trace, Action<double, double> point)
    {
        if (trace is not { Length: > 0 }) return false;
        for (int i = 0; i < trace.Length; i++) point(i, 50 - trace[i] * 49d / 32768);
        return true;
    }

    public static string RangeText((double Min, double Max)? range, int component) =>
        range is { } r ? $"{r.Min:0.##} … {r.Max:0.##}" + (component == 0 ? " IRE" : "") : "";

    public static double Level(short sample, int component) => sample / (component == 0 ? 64d : 4096d);

    public static double PlotY(double level, int component) =>
        Math.Clamp(50 - 50 * level / (component == 0 ? 120 : 1), 0, 100);
}
