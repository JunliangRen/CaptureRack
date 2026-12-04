namespace CaptureRack.Camera.Linux;

// The V4L2 stream has already removed data_offset from each borrowed memory plane.
internal sealed class V4l2Nv12
{
    internal const uint Contiguous = 0x3231564e; // NV12
    internal const uint Separate = 0x32314d4e; // NM12
    private readonly int width, height, yPitch, uvPitch, planes;
    private byte[]? packed;

    internal V4l2Nv12(CameraStreamFormat format)
    {
        var size = format.Size;
        planes = format.FourCc == Separate ? 2 : 1;
        if (size.Width is 0 or > 8192 || size.Height is 0 or > 8192 || ((size.Width | size.Height) & 1) != 0 ||
            format.Planes.Count != planes || format.Planes.Any(p => p.BytesPerLine < size.Width || p.BytesPerLine > int.MaxValue))
            throw new NotSupportedException("Unsupported V4L2 NV12 dimensions, plane count or pitch.");
        width = (int)size.Width;
        height = (int)size.Height;
        yPitch = (int)format.Planes[0].BytesPerLine;
        uvPitch = (int)format.Planes[^1].BytesPerLine;
        Encoding = format.Quantization switch
        {
            0 => format.ColorSpace == 7 ? "420f" : "NV12", // JPEG colorspace defaults to full-range YUV.
            1 => "420f",
            2 => "NV12",
            _ => throw new NotSupportedException("Unknown V4L2 NV12 quantization range.")
        };
    }

    internal string Encoding { get; }

    internal ReadOnlySpan<byte> Pack(ReadOnlySpan<byte> source, ReadOnlySpan<int> lengths)
    {
        if (lengths.Length != planes) return default;
        long uvOffset = planes == 1 ? (long)yPitch * height : lengths[0];
        long uvLength = (long)uvPitch * (height / 2 - 1) + width;
        if (uvOffset < (long)yPitch * (height - 1) + width || uvOffset + uvLength > source.Length ||
            (planes == 1 ? lengths[0] : (long)lengths[0] + lengths[1]) != source.Length)
            return default;

        int lumaBytes = width * height;
        int count = lumaBytes + lumaBytes / 2;
        if (yPitch == width && uvPitch == width && uvOffset == lumaBytes) return source[..count];

        packed ??= new byte[count];
        CopyRows(source, yPitch, height, packed);
        CopyRows(source[(int)uvOffset..], uvPitch, height / 2, packed.AsSpan(lumaBytes));
        return packed;
    }

    private void CopyRows(ReadOnlySpan<byte> source, int pitch, int rows, Span<byte> target)
    {
        for (int row = 0; row < rows; row++)
            source.Slice(row * pitch, width).CopyTo(target[(row * width)..]);
    }
}
