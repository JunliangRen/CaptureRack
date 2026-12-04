namespace CaptureRack.Camera.Linux;

// Plane lengths exclude the V4L2 data_offset. Planes may have independent pitches and trailing padding.
internal sealed class V4l2Yuv420
{
    internal const uint Nv12 = 0x3231564e, Nv12M = 0x32314d4e;
    internal const uint Yu12 = 0x32315559, Yv12 = 0x32315659, Ym12 = 0x32314d59, Ym21 = 0x31324d59;
    private readonly record struct Plane(int Width, int Height, int Pitch);
    private readonly Plane[] planes;
    private readonly bool separate;
    private readonly int frameBytes;
    private byte[]? packed;

    internal V4l2Yuv420(CameraStreamFormat format)
    {
        var size = format.Size;
        bool biPlanar = format.FourCc is Nv12 or Nv12M;
        separate = format.FourCc is Nv12M or Ym12 or Ym21;
        int count = biPlanar ? 2 : 3;
        if (size.Width is 0 or > 8192 || size.Height is 0 or > 8192 || ((size.Width | size.Height) & 1) != 0 ||
            format.Planes.Count != (separate ? count : 1))
            throw new NotSupportedException("Unsupported V4L2 4:2:0 dimensions or plane count.");
        int width = (int)size.Width, height = (int)size.Height;
        bool full = format.Quantization switch
        {
            0 => format.ColorSpace == 7, // JPEG colorspace defaults to full range.
            1 => true,
            2 => false,
            _ => throw new NotSupportedException("Unknown V4L2 quantization range.")
        };
        Encoding = format.FourCc switch
        {
            Nv12 or Nv12M => full ? "420f" : "NV12",
            Yu12 or Ym12 => full ? "f420" : "I420",
            Yv12 or Ym21 => full ? "YV12 (full)" : "YV12",
            _ => throw new NotSupportedException("Unsupported V4L2 4:2:0 layout.")
        };
        planes = new Plane[count];
        for (int i = 0; i < count; i++)
        {
            int columns = i == 0 || biPlanar ? width : width / 2;
            uint pitch = format.Planes[separate ? i : 0].BytesPerLine;
            if (i > 0 && !biPlanar && !separate)
            {
                if ((pitch & 1) != 0) throw new NotSupportedException("Cannot derive planar chroma pitch.");
                pitch /= 2;
            }
            if (pitch < columns || pitch > int.MaxValue) throw new NotSupportedException("Invalid V4L2 plane pitch.");
            planes[i] = new(columns, i == 0 ? height : height / 2, (int)pitch);
        }
        frameBytes = width * height * 3 / 2;
    }

    internal string Encoding { get; }

    internal ReadOnlySpan<byte> Pack(ReadOnlySpan<byte> source, ReadOnlySpan<int> lengths)
    {
        if (lengths.Length != (separate ? planes.Length : 1)) return default;
        Span<int> offsets = stackalloc int[3];
        long offset = 0;
        int visible = 0;
        bool tight = true;
        for (int i = 0; i < planes.Length; i++)
        {
            var plane = planes[i];
            long length = separate ? lengths[i] : i == planes.Length - 1 ? source.Length - offset : (long)plane.Height * plane.Pitch;
            if (length < (long)(plane.Height - 1) * plane.Pitch + plane.Width || offset + length > source.Length) return default;
            offsets[i] = (int)offset;
            tight &= offset == visible && plane.Pitch == plane.Width;
            visible += plane.Width * plane.Height;
            offset += length;
        }
        if (offset != source.Length || !separate && lengths[0] != source.Length) return default;
        if (tight) return source[..frameBytes];

        packed ??= new byte[frameBytes];
        int dest = 0;
        for (int i = 0; i < planes.Length; i++)
        {
            var plane = planes[i];
            for (int row = 0; row < plane.Height; row++, dest += plane.Width)
                source.Slice(offsets[i] + row * plane.Pitch, plane.Width).CopyTo(packed.AsSpan(dest));
        }
        return packed;
    }
}
