namespace CaptureRack.Camera.Linux;

// Both pixel orders store two pixels per four-byte group. The driver owns the input until requeue.
internal sealed class V4l2Packed422
{
    private readonly int height, pitch;
    private byte[]? packed;
    internal int RowBytes { get; }

    internal V4l2Packed422(CameraSize size, uint pitch)
    {
        if (size.Width is 0 or > 8192 || size.Height is 0 or > 8192)
            throw new NotSupportedException("Unsupported V4L2 packed 4:2:2 dimensions.");
        RowBytes = ((int)size.Width + 1) / 2 * 4;
        if (pitch < RowBytes || pitch > int.MaxValue)
            throw new NotSupportedException("Unsupported V4L2 packed 4:2:2 row pitch.");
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
