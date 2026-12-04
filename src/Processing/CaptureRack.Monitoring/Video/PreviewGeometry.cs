namespace CaptureRack.Monitoring.Video;

public enum PreviewAspectMode { Auto, Ratio4x3, Ratio16x9, Square1x1 }

// Insets and crop lines are in source pixels, measured from the displayed raster edges.
public sealed record PreviewRaster(int Width, int Height, int Left, int Top, int Right, int Bottom,
    (int Top, int Bottom)? Crop)
{
    public static PreviewRaster Ntsc486Reference { get; } = new(720, 486, 0, 0, 0, 0, (4, 2))
    {
        MinimumReferenceBands = true
    };

    internal bool MinimumReferenceBands { get; private init; }

    public static PreviewRaster Create(int width, int height, int left, int top, int right, int bottom, bool ntscFrame)
    {
        int extra = height - top - bottom - 480;
        (int Top, int Bottom)? crop = null;
        if (ntscFrame && extra >= 0 && height > 480)
        {
            int trimTop = (2 * extra + 1) / 3;
            crop = (top + trimTop, bottom + extra - trimTop);
        }
        return new(width, height, left, top, right, bottom, crop);
    }
}

public readonly record struct PreviewSurfaceBounds(double X, double Y, double Width, double Height);

public readonly record struct PreviewGuideLayout(
    (double Left, double Top, double Right, double Bottom) ActiveInsets,
    (int Top, int Bottom)? CropLines, (double Top, double Bottom) CropHeights)
{
    public bool CanDrawCrop => CropLines.HasValue && double.IsFinite(CropHeights.Top + CropHeights.Bottom);

    public (bool SafeArea, bool Crop) VisibleLayers(bool hasPicture, bool safeArea, bool crop) =>
        (hasPicture && safeArea, hasPicture && crop && CanDrawCrop);
}

public static class PreviewGeometry
{
    public static double DisplayAspectRatio(PreviewAspectMode mode, int width, int height, double decodedAspect) => mode switch
    {
        PreviewAspectMode.Ratio4x3 => 4d / 3,
        PreviewAspectMode.Ratio16x9 => 16d / 9,
        PreviewAspectMode.Square1x1 when width > 0 && height > 0 => (double)width / height,
        PreviewAspectMode.Square1x1 => 720d / 486,
        _ when decodedAspect > 0 => decodedAspect,
        _ => width <= 0 || height <= 0 || (width == 720 && height <= 576) ? 4d / 3 : (double)width / height
    };

    public static PreviewSurfaceBounds FitSurface(double canvasWidth, double canvasHeight, double aspectRatio, double padding)
    {
        if (!double.IsFinite(canvasWidth) || canvasWidth <= 0 || !double.IsFinite(canvasHeight) || canvasHeight <= 0)
            return default;

        var aspect = double.IsFinite(aspectRatio) && aspectRatio > 0 ? aspectRatio : 4d / 3;
        var pad = double.IsFinite(padding) ? Math.Max(0, padding) : 0;
        var availableWidth = canvasWidth - pad * 2;
        var availableHeight = canvasHeight - pad * 2;
        if (availableWidth <= 0 || availableHeight <= 0)
            return default;

        var height = Math.Min(availableWidth / aspect, availableHeight);
        var width = height * aspect;
        return new((canvasWidth - width) / 2, (canvasHeight - height) / 2, width, height);
    }

    // All distances are relative to the fitted picture surface, before UI rounding.
    public static PreviewGuideLayout MeasureGuides(double width, double height, PreviewRaster? raster)
    {
        if (raster is not { Width: > 0, Height: > 0 })
            return default;

        var insets = double.IsFinite(width + height) && width >= 0 && height >= 0
            ? (width * raster.Left / raster.Width, height * raster.Top / raster.Height,
                width * raster.Right / raster.Width, height * raster.Bottom / raster.Height)
            : default;
        if (raster.Crop is not { } crop)
            return new(insets, null, default);
        if (raster.MinimumReferenceBands && (!double.IsFinite(height) || height <= 0))
            return new(insets, crop, default);

        double top = height * crop.Top / raster.Height;
        double bottom = height * crop.Bottom / raster.Height;
        if (raster.MinimumReferenceBands)
        {
            top = Math.Max(2, top);
            bottom = Math.Max(1, bottom);
        }
        return new(insets, crop, (top, bottom));
    }
}
