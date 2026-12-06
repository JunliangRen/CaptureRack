namespace CaptureRack.Camera.Linux;

// The driver owns these bytes until requeue. Drop row padding without reordering pixels.
internal sealed class V4l2PackedRows
{
    private readonly int height, pitch;
    private byte[]? packed;
    internal int RowBytes { get; }

    internal V4l2PackedRows(CameraSize size, uint pitch, string encoding)
    {
        if (size.Width is 0 or > 8192 || size.Height is 0 or > 8192)
            throw new NotSupportedException("Unsupported V4L2 packed dimensions.");
        RowBytes = CameraPacked422.RowBytes(encoding, size.Width) is { } row ? checked((int)row) :
            PackedRgbLayout.FromEncoding(encoding) is { } rgb ? (int)size.Width * rgb.BytesPerPixel :
            throw new NotSupportedException("Unsupported packed camera format.");
        if (pitch < RowBytes || pitch > int.MaxValue)
            throw new NotSupportedException("Unsupported V4L2 packed row pitch.");
        this.pitch = (int)pitch;
        height = (int)size.Height;
    }

    internal ReadOnlySpan<byte> Pack(ReadOnlySpan<byte> source)
    {
        if (source.Length < (long)(height - 1) * pitch + RowBytes) return default;
        int count = RowBytes * height;
        if (pitch == RowBytes || height == 1) return source[..count];
        packed ??= new byte[count];
        for (int row = 0; row < height; row++)
            source.Slice(row * pitch, RowBytes).CopyTo(packed.AsSpan(row * RowBytes));
        return packed;
    }
}
