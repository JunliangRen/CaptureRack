using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using VHSDecode.Preview;

namespace CaptureRack.App;

internal sealed class RfFieldRenderer
{
    private readonly Lock renderGate = new();
    private byte[] woven = [];
    private TimeSpan? lastPairEnd;
    public PreviewFeed ScopeFeed { get; } = new() { RenderScopes = false };
    public volatile bool FullRaster;
    public volatile int FieldMode;

    internal void RenderInspection(RfFieldInspection cursor, bool fullRaster, PreviewDeinterlaceMode deinterlace,
        bool renderScopes, VideoScopeWaveformMode waveform, bool ire)
    {
        FullRaster = fullRaster;
        FieldMode = cursor.Mode;
        ScopeFeed.DeinterlaceMode = deinterlace;
        ScopeFeed.RenderScopes = renderScopes;
        ScopeFeed.ScopeWaveformMode = waveform;
        ScopeFeed.ScopeIreScale = ire;
        RenderPair(cursor.Pair);
    }

    public void RenderPair(RfPreviewDecoder.FieldPair pair, bool streaming = false)
    {
        lock (renderGate)
        {
            RenderPairCore(pair, streaming);
        }
    }

    private void RenderPairCore(RfPreviewDecoder.FieldPair pair, bool streaming)
    {
        bool full = FullRaster;
        var top = pair.Top;
        var bottom = pair.Bottom;
        var first = pair.First;
        var field = pair.Second;
        int mode = FieldMode;
        var upper = full ? top.RasterRect : top.ActiveVideoRect;
        var lower = full ? bottom.RasterRect : bottom.ActiveVideoRect;
        if (upper.Width != lower.Width || Math.Abs(upper.Height - lower.Height) > 1) return;
        int stride = checked(upper.Width * 4);
        int fullHeight = upper.Height + lower.Height;
        int height = mode switch { 2 => upper.Height, 3 => lower.Height, _ => fullHeight };
        int length = checked(stride * height);
        if (woven.Length != length) woven = new byte[length];
        // In an odd-height raster the longer field owns row zero and the final row.
        // Cropping can move the start past the other field's first retained line.
        bool topOnEvenRows = RfPreviewDecoder.TopStartsDisplayedRaster(top.Height, bottom.Height,
            upper.Y - top.RasterRect.Y, lower.Y - bottom.RasterRect.Y);
        int row = 0;
        if (mode == 0)
        {
            var even = topOnEvenRows ? top : bottom;
            var odd = topOnEvenRows ? bottom : top;
            var evenRect = topOnEvenRows ? upper : lower;
            var oddRect = topOnEvenRows ? lower : upper;
            for (int y = 0; y < Math.Max(evenRect.Height, oddRect.Height); y++)
            {
                if (y < evenRect.Height) CopyLine(even, evenRect, y);
                if (y < oddRect.Height) CopyLine(odd, oddRect, y);
            }
        }
        else
        {
            if (mode != 3) for (int y = 0; y < upper.Height; y++) CopyLine(top, upper, y);
            if (mode != 2) for (int y = 0; y < lower.Height; y++) CopyLine(bottom, lower, y);
        }
        void CopyLine(PreviewField source, PreviewRectangle bounds, int y)
        {
            int offset = (y + bounds.Y) * source.Stride + bounds.X * 4;
            source.Bgra.Span.Slice(offset, stride).CopyTo(woven.AsSpan(row++ * stride));
        }
        var upperActive = top.ActiveVideoRect;
        var lowerActive = bottom.ActiveVideoRect;
        int upperTop = upperActive.Y - upper.Y, lowerTop = lowerActive.Y - lower.Y;
        int upperBottom = upper.Height - upperTop - upperActive.Height;
        int lowerBottom = lower.Height - lowerTop - lowerActive.Height;
        int left = mode == 3 ? lowerActive.X - lower.X : upperActive.X - upper.X;
        int activeWidth = mode == 3 ? lowerActive.Width : upperActive.Width;
        int activeTop = mode switch { 0 => upperTop + lowerTop, 3 => lowerTop, _ => upperTop };
        int activeBottom = mode switch { 0 => upperBottom + lowerBottom, 2 => upperBottom, _ => lowerBottom };
        var geometry = PreviewRaster.Create(upper.Width, height, left, activeTop,
            upper.Width - left - activeWidth, activeBottom, mode == 0 && field.FieldsPerSecond > 55);
        pair = pair with { Geometry = geometry, FullRaster = full, FieldMode = mode };
        if (!streaming || lastPairEnd is { } end &&
            Math.Abs((first.Timestamp - end).TotalSeconds * field.FieldsPerSecond - 1) > 0.45)
            ScopeFeed.ResetFilter();
        lastPairEnd = field.Timestamp;
        ScopeFeed.SubmitDecodedFrame(woven, upper.Width, height, mode == 0 ? first.IsTopField == topOnEvenRows : null,
            field.FieldsPerSecond / 2, upper.Width, height, upper.Width * field.PixelAspectRatio / fullHeight, sourceTag: pair);
        if (!streaming) ScopeFeed.FlushFilter();
    }
}
