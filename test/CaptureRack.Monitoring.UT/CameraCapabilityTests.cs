using CaptureRack.Camera;
using CaptureRack.Camera.Linux;
using System.Runtime.InteropServices;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraCapabilityTests
{
    [Fact]
    public void FrameIntervalsKeepFractionalNtscRatesDistinctFromIntegerAndRoundedRates()
    {
        FrameInterval ntsc = new(1001, 30000);
        Assert.Equal(ntsc, new FrameInterval(2002, 60000));
        Assert.NotEqual(ntsc, new FrameInterval(100, 2997));
        Assert.True(ntsc.CompareTo(new(1, 30)) > 0);
        Assert.True(new FrameInterval(uint.MaxValue, uint.MaxValue - 1).CompareTo(new(1, 1)) > 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameInterval(0, 25));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameInterval(1, 0));
    }

    [Theory]
    [InlineData(1, 60, true)]
    [InlineData(1, 30, true)]
    [InlineData(1, 24, true)]
    [InlineData(1001, 30000, false)]
    [InlineData(1, 61, false)]
    [InlineData(1, 14, false)]
    public void StepIsMeasuredInTimeBetweenFrames(uint numerator, uint denominator, bool expected)
    {
        var range = new FrameIntervalRange(new(1, 60), new(1, 15), new(1, 120));
        Assert.Equal(expected, range.Contains(new(numerator, denominator)));
        Assert.False(range.Contains(default));
    }

    [Fact]
    public void ContinuousIntervalAcceptsNtscAndLargeStepProductsDoNotOverflow()
    {
        var range = new FrameIntervalRange(new(1, 60), new(1, 15));
        Assert.True(range.Contains(new(1001, 30000)));
        FrameInterval tiny = new(1, uint.MaxValue);
        Assert.True(new FrameIntervalRange(tiny, new(1, 1), tiny).Contains(new(1, 1)));
    }

    [Theory]
    [InlineData(1u, 0u, 1u)]
    [InlineData(0x80001001u, 0x1000u, 0x1000u)]
    [InlineData(0x80001001u, 0x00800000u, 0u)]
    [InlineData(0x80001001u, 0x4001u, 0u)]
    [InlineData(0x80001001u, 0x9000u, 0u)]
    public void SelectsNodeSpecificCaptureFlagsAndSkipsCodecOrMetadataNodes(uint composite, uint node, uint expected) =>
        Assert.Equal(expected, V4l2Camera.CaptureCapabilities(composite, node));

    [Fact]
    public void SizeAndIntervalUnionsDecodeDiscreteContinuousAndSteppedValues()
    {
        V4l2Io.Size size = new() { Type = 3 };
        size.Values[0] = 320; size.Values[1] = 1920; size.Values[2] = 16;
        size.Values[3] = 240; size.Values[4] = 1080; size.Values[5] = 8;
        var stepped = V4l2Camera.DecodeSize(size)!;
        Assert.True(stepped.Contains(new(1280, 720)));
        Assert.False(stepped.Contains(new(1281, 720)));
        Assert.False(stepped.Contains(new(1280, 721)));
        size.Type = 2;
        Assert.True(V4l2Camera.DecodeSize(size)!.Contains(new(1281, 721)));
        size.Type = 1;
        size.Values[1] = 240;
        Assert.Equal(new CameraSize(320, 240), V4l2Camera.DecodeSize(size)!.Maximum);
        V4l2Io.Interval interval = new() { Type = 1 };
        interval.Values[0] = 1001; interval.Values[1] = 30000;
        Assert.Equal(new FrameInterval(1001, 30000), V4l2Camera.DecodeInterval(interval)!.Maximum);
        interval.Type = 2;
        interval.Values[2] = 1; interval.Values[3] = 15;
        Assert.Null(V4l2Camera.DecodeInterval(interval)!.Step);
        interval.Type = 3;
        Assert.Null(V4l2Camera.DecodeInterval(interval));
        interval.Values[4] = 1; interval.Values[5] = 10000;
        Assert.Equal(new FrameInterval(1, 10000), V4l2Camera.DecodeInterval(interval)!.Step);
        interval.Values[3] = 0;
        Assert.Null(V4l2Camera.DecodeInterval(interval));
    }

    [Fact]
    public void EnumeratesIntervalsPerFourCcAndSizeAndKeepsCurrentOnlyWhereApplicable()
    {
        CameraSize a = new(720, 480), b = new(1280, 720);
        CameraSizeRange first = new(a, a, new(1, 1)), second = new(b, b, new(1, 1));
        CameraPixelFormat yuy2 = new(1, 1, "YUYV", [first, second]), jpeg = new(1, 2, "MJPG", [first]),
            unknown = new(9, 3, "NV12", []);
        FrameInterval ntsc = new(1001, 30000);
        var calls = new List<(uint, CameraSize)>();
        var modes = V4l2Camera.ExpandModes([yuy2, jpeg, unknown], [new(1, 1, a, ntsc)], (code, size) =>
        {
            calls.Add((code, size));
            return code == 2 ? [new(new(1, 25), new(1, 25))] : [];
        });
        Assert.Equal([(1u, a), (1u, b), (2u, a)], calls);
        Assert.Equal([new(yuy2, a, ntsc), new(yuy2, b, null), new(jpeg, a, new(1, 25)), new(unknown, null, null)], modes);
    }

    [Fact]
    public void UnenumeratedSizesStillExposeTheDriversActiveSizeAndExactInterval()
    {
        CameraPixelFormat fmt = new(9, 1, "NV12", []);
        CameraActiveFormat current = new(9, 1, new(1232, 676), new(1001, 60000));
        var modes = V4l2Camera.ExpandModes([fmt], [current], (_, _) => []);
        Assert.Equal(new CameraMode(fmt, current.Size, current.Interval), Assert.Single(modes));
    }

    [Fact]
    public void FrameRatePresetsOffTheDriverGridAreNeverOffered()
    {
        var range = new FrameIntervalRange(new(1, 60), new(1, 15), new(1, 120));
        var rates = CameraModePresets.Intervals(range, new(1, 48)).ToList();
        Assert.DoesNotContain(new FrameInterval(1, 48), rates);
        Assert.DoesNotContain(new FrameInterval(1001, 30000), rates);
        Assert.Contains(new FrameInterval(1, 24), rates);
    }

    [Fact]
    public void NativeIoctlEncodingMatchesLinux64Uapi()
    {
        Assert.Equal(0x80685600u, V4l2Io.Request<V4l2Io.Capability>(0, true));
        Assert.Equal(0xc0405602u, V4l2Io.Request<V4l2Io.Format>(2));
        Assert.Equal(0xc0d05604u, V4l2Io.Request<V4l2Io.ActiveFormat>(4));
        Assert.Equal(0xc0cc5615u, V4l2Io.Request<V4l2Io.StreamParameters>(21));
        Assert.Equal(0xc02c564au, V4l2Io.Request<V4l2Io.Size>(74));
        Assert.Equal(0xc034564bu, V4l2Io.Request<V4l2Io.Interval>(75));
        Assert.Equal(8, Marshal.OffsetOf<V4l2Io.ActiveFormat>("Width").ToInt32());
        Assert.Equal("YUYV", V4l2Camera.FourCcName(0x56595559));
    }
}
