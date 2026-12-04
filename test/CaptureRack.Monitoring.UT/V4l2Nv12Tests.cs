using CaptureRack.Camera;
using CaptureRack.Camera.Linux;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class V4l2Nv12Tests
{
    private static CameraStreamFormat Format(bool separate, uint yPitch, uint uvPitch = 4) =>
        new(new(4, 4), separate ? V4l2Yuv420.Nv12M : V4l2Yuv420.Nv12, 1, new(1, 30),
            separate ? [new(yPitch, 4096), new(uvPitch, 4096)] : [new(yPitch, 4096)]);

    [Theory]
    [InlineData(false, 4, 4, 0)]
    [InlineData(false, 7, 7, 0)]
    [InlineData(true, 4, 4, 0)]
    [InlineData(true, 5, 7, 3)]
    [InlineData(true, 7, 4, 0)]
    public void PacksOnlyVisibleRowsAndRejectsMissingChroma(bool separate, int yPitch, int uvPitch, int planeTail)
    {
        var layout = new V4l2Yuv420(Format(separate, (uint)yPitch, (uint)uvPitch));
        int boundary = separate ? yPitch * 3 + 4 + planeTail : yPitch * 4;
        byte[] source = [.. Enumerable.Repeat((byte)255, boundary + uvPitch + 4)];
        for (int y = 0; y < 6; y++)
        {
            int offset = y < 4 ? y * yPitch : boundary + (y - 4) * uvPitch;
            for (int x = 0; x < 4; x++) source[offset + x] = (byte)(y * 4 + x);
        }
        int[] lengths = separate ? [boundary, source.Length - boundary] : [source.Length];
        Assert.Equal(Enumerable.Range(0, 24).Select(i => (byte)i), layout.Pack(source, lengths).ToArray());
        lengths[^1]--;
        Assert.True(layout.Pack(source.AsSpan(..^1), lengths).IsEmpty);
    }

    [Theory]
    [InlineData(0, 0, "NV12")]
    [InlineData(0, 7, "420f")]
    [InlineData(1, 1, "420f")]
    [InlineData(2, 7, "NV12")]
    public void ResolvesNegotiatedRange(uint quantization, uint colorspace, string expected) =>
        Assert.Equal(expected, new V4l2Yuv420(Format(false, 4) with { ColorSpace = colorspace, Quantization = quantization }).Encoding);

    [Fact]
    public void RejectsUnsupportedLayoutsAndTruncatedOrMismatchedPlaneBoundaries()
    {
        var fmt = Format(true, 4);
        foreach (var invalid in new[] { fmt with { Size = new(3, 4) }, fmt with { Size = new(4, 3) },
            fmt with { Size = new(0, 0) }, fmt with { Size = new(8194, 4) }, Format(true, 2), Format(true, 4, 2),
            fmt with { Planes = [new(4, 32)] }, fmt with { Quantization = 9 } })
            Assert.Throws<NotSupportedException>(() => new V4l2Yuv420(invalid));
        var layout = new V4l2Yuv420(fmt);
        byte[] frame = new byte[24];
        Assert.True(layout.Pack(frame, [15, 9]).IsEmpty);
        Assert.True(layout.Pack(frame, [16, 7]).IsEmpty);
        Assert.True(layout.Pack(frame, [24]).IsEmpty);
        Assert.True(new V4l2Yuv420(Format(false, int.MaxValue)).Pack(frame, [24]).IsEmpty);
        Assert.Null(CameraVideoStream.LinuxEncoding(0x32314d54)); // tiled TM12
    }
}
