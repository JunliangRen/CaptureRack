using System.Buffers.Binary;
using CaptureRack.Camera;

namespace CaptureRack.Monitoring.Video;

public static class CameraPreviewPixels
{
    public static (int Width, int Height) DisplaySize(int width, int height)
    {
        double scale = Math.Min(1, Math.Min(1280d / width, 720d / height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    // A negotiated image size can include row padding. A final row needs only its image data.
    public static bool HasCompleteRawFrame(int width, int height, string encoding, uint? imageBytes, int count)
    {
        if (width is not (> 0 and <= 8192) || height is not (> 0 and <= 8192) || count <= 0)
            return false;
        var yuv = CameraYuv420.FromEncoding(encoding);
        if (yuv.HasValue && ((width | height) & 1) != 0)
            return false;
        int minimum = MinimumStride(width, encoding, RgbLayout(encoding));
        int rows = height + (yuv.HasValue ? height / 2 : 0);
        long pitch = minimum;
        if (imageBytes is > 0 && imageBytes.Value % rows == 0)
        {
            long inferred = imageBytes.Value / rows;
            if (inferred >= minimum && (!yuv.HasValue || (inferred & 1) == 0))
                pitch = inferred;
        }
        // For three-plane YUV the final chroma row has half the luma pitch and width.
        long finalPadding = pitch - minimum;
        if (yuv is { BiPlanar: false }) finalPadding /= 2;
        return count >= pitch * rows - finalPadding;
    }

    public static bool TryConvert(int width, int height, uint? imageBytes, bool bitmapBottomUp, bool interlaced,
        string encoding, ReadOnlySpan<byte> source, Span<byte> bgra, int outputWidth, int outputHeight, int? bytesPerLine = null)
    {
        if (width is not (> 0 and <= 8192) || height is not (> 0 and <= 8192) ||
            outputWidth is not (> 0 and <= 1280) || outputHeight is not (> 0 and <= 720))
            return false;
        var yuv = CameraYuv420.FromEncoding(encoding);
        bool planar = yuv.HasValue, biPlanar = yuv?.BiPlanar == true;
        bool fullRange = yuv?.FullRange == true, vFirst = yuv?.VFirst == true;
        if (planar && ((width | height) & 1) != 0)
            return false;
        var rgb = RgbLayout(encoding);
        int minimumStride = MinimumStride(width, encoding, rgb);
        int stride = minimumStride;
        int chromaStride = biPlanar ? stride : stride / 2;
        int chromaRows = height / 2;
        var available = imageBytes is > 0 && imageBytes.Value <= source.Length
            ? (int)imageBytes.Value : source.Length;
        if (bytesPerLine is { } pitch)
        {
            if (pitch < minimumStride || (long)pitch * (height + (planar ? chromaRows : 0)) > int.MaxValue ||
                (planar && (pitch & 1) != 0)) return false;
            stride = pitch;
            chromaStride = biPlanar ? pitch : pitch / 2;
        }
        else if (planar)
        {
            // NV12 and I420 derived layouts use the luma pitch and half-resolution chroma.
            int inferred = available / (height + chromaRows);
            if (inferred >= stride && (inferred & 1) == 0 && inferred * (height + chromaRows) == available)
                stride = inferred;
            chromaStride = biPlanar ? stride : stride / 2;
        }
        else if (available % height == 0 && available / height >= stride)
        {
            stride = available / height;
        }
        int lumaBytes = stride * height;
        int chromaBytes = chromaStride * chromaRows;
        int required = planar ? lumaBytes + chromaBytes * (biPlanar ? 1 : 2) :
            bytesPerLine.HasValue ? (height - 1) * stride + minimumStride : lumaBytes;
        if (source.Length < required || bgra.Length < outputWidth * outputHeight * 4)
            return false;

        bool hd = encoding == "HDYC" || height > 576;
        bool bottomUp = (encoding is "RGB24" or "RGB32") && bitmapBottomUp;
        bool preserveFields = interlaced && ((height | outputHeight) & 1) == 0;
        for (int row = 0; row < outputHeight; row++)
        {
            int y = preserveFields ? ((row / 2 * height / outputHeight) * 2 + row % 2) : row * height / outputHeight;
            int rowOffset = (bottomUp ? height - y - 1 : y) * stride;
            var scanline = source.Slice(rowOffset, minimumStride);
            var dest = bgra.Slice(row * outputWidth * 4, outputWidth * 4);
            for (int column = 0; column < outputWidth; column++)
            {
                int x = column * width / outputWidth;
                var pixel = dest.Slice(column * 4, 4);
                pixel[3] = 255;
                if (planar)
                {
                    int uv = lumaBytes + (y / 2) * chromaStride;
                    int u, v;
                    if (biPlanar)
                    {
                        uv += x & ~1;
                        u = source[uv];
                        v = source[uv + 1];
                    }
                    else
                    {
                        uv += x / 2;
                        int first = source[uv], second = source[uv + chromaBytes];
                        u = vFirst ? second : first;
                        v = vFirst ? first : second;
                    }
                    if (fullRange) WriteFullRangeYuv(pixel, scanline[x], u, v, hd);
                    else WriteYuv(pixel, scanline[x], u, v, hd);
                }
                else if (rgb is { } layout)
                {
                    int offset = x * layout.BytesPerPixel;
                    pixel[0] = scanline[offset + layout.Blue];
                    pixel[1] = scanline[offset + layout.Green];
                    pixel[2] = scanline[offset + layout.Red];
                }
                else
                    WritePacked(pixel, scanline, x, encoding, hd);
            }
        }
        return true;
    }

    private static PackedRgbLayout? RgbLayout(string encoding) =>
        PackedRgbLayout.FromEncoding(encoding switch
        {
            "RGB24" => "bgr24",
            "RGB32" => "bgr0",
            "L16_IR" => "gray16le",
            "L8_IR" or "GREY" or "Y800" => "gray",
            _ => encoding
        });

    private static int MinimumStride(int width, string encoding, PackedRgbLayout? rgb) =>
        encoding switch
        {
            "RGB24" => (width * 3 + 3) & ~3,
            "RGB32" or "r210" => width * 4,
            "v210" => ((width + 5) / 6) * 16,
            "YUY2" or "UYVY" or "HDYC" or "YVYU" => ((width + 1) / 2) * 4,
            _ => width * (rgb?.BytesPerPixel ?? 1)
        };

    private static void WritePacked(Span<byte> pixel, ReadOnlySpan<byte> row, int x, string encoding, bool hd)
    {
        switch (encoding)
        {
            case "YUY2":
            case "YVYU":
                int yuy2 = (x / 2) * 4;
                WriteYuv(pixel, row[yuy2 + (x % 2) * 2], row[yuy2 + (encoding == "YUY2" ? 1 : 3)],
                    row[yuy2 + (encoding == "YUY2" ? 3 : 1)], hd);
                break;
            case "UYVY":
            case "HDYC":
                int uyvy = (x / 2) * 4;
                WriteYuv(pixel, row[uyvy + 1 + (x % 2) * 2], row[uyvy], row[uyvy + 2], hd);
                break;
            case "v210":
                ReadV210(row, x, out int y, out int u, out int v);
                WriteYuv(pixel, y >> 2, u >> 2, v >> 2, hd);
                break;
            case "r210":
                uint rgb = BinaryPrimitives.ReadUInt32BigEndian(row[(x * 4)..]);
                pixel[0] = (byte)(rgb >> 2);
                pixel[1] = (byte)(rgb >> 12);
                pixel[2] = (byte)(rgb >> 22);
                break;
            default:
                pixel[0] = pixel[1] = pixel[2] = row[x];
                break;
        }
    }

    private static void ReadV210(ReadOnlySpan<byte> row, int x, out int y, out int u, out int v)
    {
        var group = row[(x / 6 * 16)..];
        uint a = BinaryPrimitives.ReadUInt32LittleEndian(group);
        uint b = BinaryPrimitives.ReadUInt32LittleEndian(group[4..]);
        uint c = BinaryPrimitives.ReadUInt32LittleEndian(group[8..]);
        uint d = BinaryPrimitives.ReadUInt32LittleEndian(group[12..]);
        int offset = x % 6;
        y = (int)((offset switch { 0 => a >> 10, 1 => b, 2 => b >> 20, 3 => c >> 10, 4 => d, _ => d >> 20 }) & 1023);
        u = (int)((offset < 2 ? a : offset < 4 ? b >> 10 : c >> 20) & 1023);
        v = (int)((offset < 2 ? a >> 20 : offset < 4 ? c : d >> 10) & 1023);
    }

    private static void WriteFullRangeYuv(Span<byte> pixel, int y, int u, int v, bool hd)
    {
        int cb = u - 128, cr = v - 128;
        pixel[0] = Clip(256 * y + (hd ? 475 : 454) * cb);
        pixel[1] = Clip(256 * y - (hd ? 48 : 88) * cb - (hd ? 120 : 183) * cr);
        pixel[2] = Clip(256 * y + (hd ? 403 : 359) * cr);
    }

    private static void WriteYuv(Span<byte> pixel, int y, int u, int v, bool hd)
    {
        int luma = 298 * (y - 16);
        int cb = u - 128, cr = v - 128;
        pixel[0] = Clip(luma + (hd ? 541 : 516) * cb);
        pixel[1] = Clip(luma - (hd ? 55 : 100) * cb - (hd ? 136 : 208) * cr);
        pixel[2] = Clip(luma + (hd ? 459 : 409) * cr);
    }

    private static byte Clip(int value) => (byte)Math.Clamp((value + 128) >> 8, 0, 255);
}
