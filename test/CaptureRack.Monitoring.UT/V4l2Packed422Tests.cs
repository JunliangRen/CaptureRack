using CaptureRack.Camera.Linux;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class V4l2Packed422Tests
{
    [Theory]
    [InlineData(3u, 8u, 0)]
    [InlineData(4u, 8u, 7)]
    [InlineData(4u, 12u, 0)]
    [InlineData(3u, 16u, 8)]
    public void KeepsOnlyCompletePixelPairsAcrossRows(uint width, uint pitch, int tail)
    {
        var layout = new V4l2PackedRows(new(width, 3), pitch, "YUY2");
        byte[] source = [.. Enumerable.Repeat((byte)0xed, (int)pitch * 2 + 8 + tail)];
        byte[] expected = [.. Enumerable.Range(1, 24).Select(i => (byte)i)];
        for (int row = 0; row < 3; row++)
            expected.AsSpan(row * 8, 8).CopyTo(source.AsSpan(row * (int)pitch));
        Assert.Equal(8, layout.RowBytes);
        var result = layout.Pack(source);
        Assert.Equal(expected, result.ToArray());
        source[0] = 100;
        Assert.Equal(pitch == 8 ? 100 : 1, result[0]);
        Assert.True(layout.Pack(source.AsSpan(0, (int)pitch * 2 + 7)).IsEmpty);
        Assert.Equal(100, layout.Pack(source)[0]);
    }

    [Fact]
    public void LastRowNeedsNoPaddingAndInvalidPitchCannotWrap()
    {
        var single = new V4l2PackedRows(new(2, 1), int.MaxValue, "YUY2");
        byte[] source = [1, 2, 3, 4];
        var result = single.Pack(source);
        source[3] = 42;
        Assert.Equal(42, result[3]);
        Assert.True(new V4l2PackedRows(new(2, 3), int.MaxValue, "YUY2").Pack(source).IsEmpty);
        Assert.Throws<NotSupportedException>(() => new V4l2PackedRows(new(3, 1), 6, "YUY2"));
        Assert.Throws<NotSupportedException>(() => new V4l2PackedRows(new(2, 1), uint.MaxValue, "YUY2"));
        Assert.Throws<NotSupportedException>(() => new V4l2PackedRows(new(0, 1), 8, "YUY2"));
        Assert.Throws<NotSupportedException>(() => new V4l2PackedRows(new(1, 8193), 8, "YUY2"));
    }
}
