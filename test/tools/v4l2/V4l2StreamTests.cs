using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CaptureRack.Camera;
using CaptureRack.Camera.Linux;
using Xunit;

namespace CaptureRack.Monitoring.UT;

[SupportedOSPlatform("linux")]
public sealed class V4l2StreamTests
{
    private static readonly IntPtr Library;
    static V4l2StreamTests() => Library = InstallFixture();

    private static IntPtr InstallFixture()
    {
        var lib = NativeLibrary.Load(Environment.GetEnvironmentVariable("CAPTURERACK_V4L2_STREAM_FIXTURE")
            ?? throw new InvalidOperationException("Missing Linux stream fixture."));
        NativeLibrary.SetDllImportResolver(typeof(V4l2Stream).Assembly,
            (name, _, _) => name == "libc" ? lib : IntPtr.Zero);
        return lib;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Counter();
    private static uint Count(string name) => Marshal.GetDelegateForFunctionPointer<Counter>(
        NativeLibrary.GetExport(Library, name))();

    private static CameraMode Mode(bool multi) => new(new(multi ? 9u : 1u,
        multi ? 0x32314d4eu : 0x56595559u, multi ? "NM12" : "YUYV", []), new(4, 2), new(1001, 30000));

    [Theory]
    [InlineData(1u, 16)]
    [InlineData(9u, 12)]
    public void UnknownLayoutCountsOnlyDeliveredBytesAcrossPlanes(uint group, int bytes)
    {
        var mode = new CameraInspectorMode(group, 0x5a5a5a5a, 0x5a5a5a5a, "ZZZZ", new(4, 2), new(1001, 30000));
        var check = CameraFormatCheck.Run("fixture/normal", mode, true, TestContext.Current.CancellationToken);
        Assert.Null(check.Failure);
        Assert.True(check.Negotiated!.UnknownLayout);
        Assert.False(check.Negotiated.CanRecord);
        Assert.Equal(bytes, check.Sample!.Bytes);
        Assert.Null(check.Sample.PictureComplete);
        var sequence = check.InputVideoSequence!.Value;
        Assert.Equal(check.VideoPackets!.Samples, sequence.NumberedFrames);
        Assert.Equal(sequence.NumberedFrames - 1, sequence.ComparableIntervals);
        Assert.Equal(1, sequence.MissingFrames); // The ioctl fixture skips one number after wrapping at UINT32_MAX.
        Assert.Null(check.VideoOutputDrops);
        CheckCleanup();
    }

    [Theory]
    [InlineData("input-route", true)]
    [InlineData("input-reject", false)]
    [InlineData("input-mismatch", false)]
    [InlineData("normal", false)]
    public void CaptureConfirmsConnectorBeforeNegotiation(string scenario, bool success)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(4));
        bool received = false;
        void Stream() => V4l2Stream.Run("fixture/" + scenario, Mode(false) with { Input = new(1, "S-Video") },
            _ => Assert.True(success), (sample, lengths, sequence, flags, field) => { received = true; stop.Cancel(); }, stop.Token);
        if (success) Stream();
        else Assert.Throws<IOException>(Stream);
        Assert.Equal(success, received);
        CheckCleanup();
    }

    [Fact]
    public void ProbeReadsDriverIndexAndNameAndAvoidsResettingCurrentInput()
    {
        using var device = V4l2Camera.OpenCaptureNode("fixture/input-probe", true)!;
        var token = TestContext.Current.CancellationToken;
        var probe = device.Probe(token);
        Assert.Equal(new CameraInput[] { new(0, "Composite"), new(1, "S-Video") }, probe.Inputs);
        Assert.Equal(probe.Inputs[0], probe.CurrentInput);
        using var fd = File.OpenHandle("/dev/null");
        V4l2Camera.SelectInput(fd, 1);
        V4l2Camera.SelectInput(fd, 1);
        Assert.Equal(1u, Count("fixture_input_sets"));
        Assert.Equal(probe.Inputs[1], device.Probe(token).CurrentInput);
    }

    [Theory]
    [InlineData("input-route", true)]
    [InlineData("input-readonly", false)]
    [InlineData("input-reject", false)]
    [InlineData("input-mismatch", false)]
    public void InspectionReturnsActualConnectorAfterAnUnconfirmedRequest(string scenario, bool accepted)
    {
        var (probe, error) = V4l2Camera.Inspect("fixture/" + scenario, 1, TestContext.Current.CancellationToken);
        Assert.Equal(accepted, error == null);
        Assert.Equal(probe.Inputs[accepted ? 1 : 0], probe.CurrentInput);
    }

    private static void CheckCleanup()
    {
        Assert.DoesNotContain("memfd:capturerack-v4l2-stream", File.ReadAllText("/proc/self/maps"));
        Assert.DoesNotContain(Directory.EnumerateFiles("/proc/self/fd"),
            f => new FileInfo(f).LinkTarget?.Contains("memfd:capturerack-v4l2-stream") == true);
    }

    [Theory]
    [InlineData("Pan", -36000, 36000, 3600, 0, -7200)]
    [InlineData("Tilt", -18000, 18000, 3600, 0, 3600)]
    [InlineData("Iris", 2, 16, 2, 4, 10)]
    public void ManualCameraControlUsesDriverRangeAndReadback(string id, int min, int max, int step, int initial, int target)
    {
        using var handle = File.OpenHandle("/dev/null");
        var token = TestContext.Current.CancellationToken;
        CameraProperty Read(CameraPropertyChange? change) =>
            Assert.Single(V4l2Controls.Access(handle, change, token), p => p.Id == id);
        var observed = Read(null);
        Assert.Equal((min, max, step, (int?)initial), (observed.Minimum, observed.Maximum, observed.Step, observed.DefaultValue));
        Assert.True(observed.SupportsManual);
        Assert.False(observed.SupportsAuto);
        try
        {
            Assert.Equal(target, Read(new(id, target, false)).Value);
            Assert.Throws<ArgumentOutOfRangeException>(() => Read(new(id, target + 1, false)));
            Assert.Throws<ArgumentOutOfRangeException>(() => Read(new(id, max + step, false)));
            Assert.Throws<ArgumentOutOfRangeException>(() => Read(new(id, target, true)));
            Assert.Throws<NotSupportedException>(() => V4l2Controls.Access(handle, new("Roll", 0, false), token));
            Assert.Equal(target, Read(null).Value);
        }
        finally { Read(new(id, observed.Value, false)); }
    }

    [Theory]
    [InlineData("Focus", 55, 85)]
    [InlineData("WhiteBalance", 5250, 5151)]
    [InlineData("Exposure", 330, 600)]
    public void ControlChangesValidateRangesReadBackAndRestoreModeOnRejection(string id, int manual, int rejected)
    {
        using var handle = File.OpenHandle("/dev/null");
        var token = TestContext.Current.CancellationToken;
        CameraProperty Apply(CameraPropertyChange? change) =>
            Assert.Single(V4l2Controls.Access(handle, change, token), p => p.Id == id);
        var original = Apply(null);
        Assert.True(original.SupportsManual && original.SupportsAuto);
        Assert.True(Apply(new(id, manual, true)).IsAutomatic);
        if (id == "Focus") Assert.Throws<IOException>(() => Apply(new(id, rejected, false)));
        else Assert.Throws<ArgumentOutOfRangeException>(() => Apply(new(id, rejected, false)));
        Assert.True(Apply(null).IsAutomatic);
        Assert.Equal(original.Value, Apply(null).Value);
        var readback = Apply(new(id, manual, false));
        Assert.False(readback.IsAutomatic);
        Assert.Equal(manual, readback.Value);
        Apply(new(id, original.Value, false));
        Apply(new(id, original.Value, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NegotiatesActualRateAndDeliversBorrowedFramesWithDriverTiming(bool multi)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        int frame = 0;
        var mode = Mode(multi);
        V4l2Stream.Run("fixture/normal", mode, format =>
        {
            Assert.Equal(mode.Size, format.Size);
            Assert.Equal(new FrameInterval(1, 30), format.Interval);
            Assert.Equal(mode.Format.FourCc, format.FourCc);
            Assert.Equal(multi ? 2 : 1, format.Planes.Count);
            Assert.All(format.Planes, p => Assert.Equal(multi ? 4u : 8u, p.BytesPerLine));
        }, (sample, lengths, sequence, flags, field) =>
        {
            Assert.Equal(unchecked(uint.MaxValue + (uint)frame + (frame >= 2 ? 1u : 0u)), sequence);
            Assert.Equal(TimeSpan.FromTicks(frame * 333330L), sample.StartTime);
            Assert.Equal(frame >= 2, sample.Discontinuity);
            Assert.Equal(frame == 3, (flags & 0x40) != 0);
            Assert.Equal(sequence, sample.FrameSequence);
            Assert.Equal(1u, field);
            Assert.Equal(multi ? new[] { 8, 4 } : [16], lengths.ToArray());
            Assert.True(sample.Bytes[..lengths[0]].IndexOfAnyExcept((byte)(0x20 + frame)) < 0);
            if (multi) Assert.True(sample.Bytes[lengths[0]..].IndexOfAnyExcept((byte)(0x21 + frame)) < 0);
            if (++frame == 4) stop.Cancel();
        }, stop.Token);
        Assert.Equal(4, frame);
        Assert.Equal(4u, Count("stream_returns"));
        Assert.Equal(1u, Count("stream_stops"));
        CheckCleanup();
    }

    [Theory]
    [InlineData(0x3247504du, false)]
    [InlineData(0x34363248u, false)]
    [InlineData(0x43564548u, false)]
    [InlineData(0x47504a4du, true)]
    [InlineData(0x56595559u, true)]
    public void ReorderedTimestampSequenceGapAndDriverErrorAreIndependent(uint code, bool unexpectedRegression)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        var packets = new List<(long?, bool)>();
        var mode = Mode(false);
        mode = mode with { Format = mode.Format with { FourCc = code } };
        V4l2Stream.Run("fixture/reordered-clock", mode, _ => { }, (sample, _, _, _, _) =>
        {
            packets.Add((sample.StartTime?.Ticks, sample.Discontinuity));
            if (packets.Count == 6) stop.Cancel();
        }, stop.Token);
        Assert.Equal([(0L, false), (999990L, false), (333330L, unexpectedRegression),
            (666660L, true), (1333320L, true), (1666650L, false)], packets);
        CheckCleanup();
    }

    [Theory]
    [InlineData(false, "normal", "NV12")]
    [InlineData(false, "legacy-range", "420f")]
    [InlineData(true, "normal", "420f")]
    [InlineData(true, "short-uv", "420f")]
    public void NormalizedCameraStreamPreservesTimeAndFlagsAndRejectsShortChroma(bool separate, string scenario, string encoding)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        uint code = separate ? V4l2Yuv420.Nv12M : V4l2Yuv420.Nv12;
        var mode = new CameraInspectorMode(separate ? 9u : 1u, code, code, separate ? "NM12" : "NV12", new(4, 2), new(1001, 30000));
        int frames = 0;
        CameraVideoStream.Run("fixture/" + scenario, mode, fmt =>
        {
            Assert.Equal(encoding, fmt.Encoding);
            Assert.Equal(4, fmt.Stride);
            Assert.True(fmt.CanRecord && fmt.IsComplete(12));
        }, (sample, scan, corrupt) =>
        {
            bool shortFrame = scenario == "short-uv" && frames == 1;
            Assert.Equal(shortFrame || frames == 3, corrupt);
            Assert.Equal(unchecked(uint.MaxValue + (uint)frames + (frames >= 2 ? 1u : 0u)), sample.FrameSequence);
            Assert.Equal(frames >= 2, sample.Discontinuity);
            Assert.Equal(CameraScan.Progressive, scan);
            Assert.Equal(TimeSpan.FromTicks(frames * 333330L), sample.StartTime);
            Assert.Equal(shortFrame ? 0 : 12, sample.Bytes.Length);
            if (!shortFrame)
            {
                Assert.True(sample.Bytes[..8].IndexOfAnyExcept((byte)(0x20 + frames)) < 0);
                Assert.True(sample.Bytes[8..].IndexOfAnyExcept((byte)(0x20 + frames + (separate ? 1 : 0))) < 0);
            }
            if (++frames == 4) stop.Cancel();
        }, () => Assert.Fail("V4L2 exposes gaps through the sample."), stop.Token);
        Assert.Equal(4, frames);
        Assert.Equal(4u, Count("stream_returns"));
        Assert.Equal(1u, Count("stream_stops"));
        CheckCleanup();
    }

    [Fact]
    public void RgbCapturePacksRowsAndFlagsATruncatedFrame()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        const uint rgb3 = 0x33424752;
        var mode = new CameraInspectorMode(1, rgb3, rgb3, "RGB3", new(3, 2), new(1001, 30000));
        int frame = 0;
        CameraVideoStream.Run("fixture/rgb-rows", mode, format =>
        {
            Assert.Equal("rgb24", format.Encoding);
            Assert.Equal(9, format.Stride);
            Assert.True(format.CanRecord && format.IsComplete(18));
        }, (sample, scan, corrupt) =>
        {
            Assert.Equal(CameraScan.Progressive, scan);
            Assert.Equal(TimeSpan.FromTicks(frame * 333330L), sample.StartTime);
            Assert.Equal(frame == 1, corrupt);
            if (corrupt) Assert.True(sample.Bytes.IsEmpty);
            else Assert.Equal(Enumerable.Range(frame, 18).Select(i => (byte)i).ToArray(), sample.Bytes.ToArray());
            if (++frame == 3) stop.Cancel();
        }, () => Assert.Fail("Unexpected drop notification."), stop.Token);
        Assert.Equal(3, frame);
        Assert.Equal(3u, Count("stream_returns"));
        CheckCleanup();
    }

    [Theory]
    [InlineData("bad-map", false, false)]
    [InlineData("bad-index", false, true)]
    [InlineData("bad-length", false, true)]
    [InlineData("bad-offset", true, true)]
    [InlineData("disconnect", false, true)]
    public void RejectsInvalidFramesAndReleasesPartialMappings(string scenario, bool multi, bool started)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        var error = Record.Exception(() => V4l2Stream.Run("fixture/" + scenario, Mode(multi), _ => { },
            (_, _, _, _, _) => Assert.Fail("Unexpected delivery"), stop.Token));
        Assert.True(error is IOException or System.ComponentModel.Win32Exception or InvalidDataException, error?.ToString());
        Assert.Equal(started ? 1u : 0u, Count("stream_stops"));
        CheckCleanup();
    }

    [Fact]
    public void DeviceReplacedByMetadataNodeCannotStartStreaming()
    {
        Assert.Throws<NotSupportedException>(() => V4l2Stream.Run("fixture/replaced", Mode(false), _ => Assert.Fail(),
            (_, _, _, _, _) => Assert.Fail(), TestContext.Current.CancellationToken));
        Assert.Equal(0u, Count("stream_stops"));
        CheckCleanup();
    }

    [Fact]
    public async Task CancellationWakesIdlePollAndReleasesDevice()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var run = Task.Run(() => V4l2Stream.Run("fixture/idle", Mode(false), _ => started.SetResult(),
            (_, _, _, _, _) => Assert.Fail("Idle driver delivered a frame"), stop.Token), stop.Token);
        try { await started.Task.WaitAsync(TimeSpan.FromSeconds(3), stop.Token); }
        finally { await stop.CancelAsync(); }
        await run.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(1u, Count("stream_stops"));
        CheckCleanup();
    }

    [Fact]
    public void ReportsFailedUnmapAfterReleasingEveryBuffer()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var error = Assert.Throws<System.ComponentModel.Win32Exception>(() =>
            V4l2Stream.Run("fixture/unmap-error", Mode(false), _ => stop.Cancel(),
                (_, _, _, _, _) => Assert.Fail(), stop.Token));
        Assert.Equal(5, error.NativeErrorCode);
        CheckCleanup();
    }

    [Fact]
    public void PreservesConsumerFailureWhenStreamOffAlsoFails()
    {
        var error = Assert.Throws<InvalidOperationException>(() => V4l2Stream.Run("fixture/stop-error", Mode(false), _ => { },
            (_, _, _, _, _) => throw new InvalidOperationException("consumer"), TestContext.Current.CancellationToken));
        Assert.Equal("consumer", error.Message);
        Assert.Equal(1u, Count("stream_stops"));
        CheckCleanup();
    }
}
