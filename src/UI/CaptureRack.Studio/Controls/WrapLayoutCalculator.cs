namespace CaptureRack.App;

public readonly record struct WrapItemRect(double X, double Y, double Width, double Height);

public static class WrapLayoutCalculator
{
    public static double NormalizeChildAvailableWidth(double availableWidth) =>
        double.IsInfinity(availableWidth) || double.IsNaN(availableWidth)
            ? double.PositiveInfinity
            : Math.Max(0, availableWidth);

    public static (double Width, double Height) Measure(
        IReadOnlyList<(double Width, double Height)> items,
        double availableWidth,
        double horizontalSpacing,
        double verticalSpacing)
    {
        var maxWidth = double.IsInfinity(availableWidth) || double.IsNaN(availableWidth)
            ? double.PositiveInfinity
            : Math.Max(0, availableWidth);
        var hSpacing = Math.Max(0, horizontalSpacing);
        var vSpacing = Math.Max(0, verticalSpacing);

        double lineWidth = 0;
        double lineHeight = 0;
        double totalWidth = 0;
        double totalHeight = 0;
        var hasItemOnLine = false;

        foreach (var (rawW, rawH) in items)
        {
            var w = Math.Max(0, double.IsNaN(rawW) ? 0 : rawW);
            var h = Math.Max(0, double.IsNaN(rawH) ? 0 : rawH);
            var candidateWidth = hasItemOnLine ? lineWidth + hSpacing + w : w;

            if (hasItemOnLine && candidateWidth > maxWidth)
            {
                totalWidth = Math.Max(totalWidth, lineWidth);
                totalHeight += lineHeight + vSpacing;
                lineWidth = w;
                lineHeight = h;
                hasItemOnLine = true;
            }
            else
            {
                lineWidth = candidateWidth;
                lineHeight = Math.Max(lineHeight, h);
                hasItemOnLine = true;
            }
        }

        totalWidth = Math.Max(totalWidth, lineWidth);
        totalHeight += lineHeight;
        return (totalWidth, totalHeight);
    }

    public static WrapItemRect[] Arrange(
        IReadOnlyList<(double Width, double Height)> items,
        double finalWidth,
        double horizontalSpacing,
        double verticalSpacing)
    {
        var maxWidth = double.IsInfinity(finalWidth) || double.IsNaN(finalWidth)
            ? double.PositiveInfinity
            : Math.Max(0, finalWidth);
        var hSpacing = Math.Max(0, horizontalSpacing);
        var vSpacing = Math.Max(0, verticalSpacing);

        var rects = new WrapItemRect[items.Count];
        double x = 0;
        double y = 0;
        double lineHeight = 0;
        var hasItemOnLine = false;

        for (var i = 0; i < items.Count; i++)
        {
            var w = Math.Max(0, double.IsNaN(items[i].Width) ? 0 : items[i].Width);
            var h = Math.Max(0, double.IsNaN(items[i].Height) ? 0 : items[i].Height);
            var startX = hasItemOnLine ? x + hSpacing : 0;

            if (hasItemOnLine && startX + w > maxWidth)
            {
                y += lineHeight + vSpacing;
                lineHeight = 0;
                startX = 0;
            }

            rects[i] = new WrapItemRect(startX, y, w, h);
            x = startX + w;
            lineHeight = Math.Max(lineHeight, h);
            hasItemOnLine = true;
        }

        return rects;
    }
}
