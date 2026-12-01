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

    public static double Level(short sample, int component) => sample / (component == 0 ? 64d : 4096d);

    public static double PlotY(double level, int component) =>
        Math.Clamp(50 - 50 * level / (component == 0 ? 120 : 1), 0, 100);
}
