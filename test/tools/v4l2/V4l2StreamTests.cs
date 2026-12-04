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

    private static void CheckCleanup()
    {
        Assert.DoesNotContain("memfd:capturerack-v4l2-stream", File.ReadAllText("/proc/self/maps"));
        Assert.DoesNotContain(Directory.EnumerateFiles("/proc/self/fd"),
            f => new FileInfo(f).LinkTarget?.Contains("memfd:capturerack-v4l2-stream") == true);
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
    [InlineData(false, "normal", "NV12")]
    [InlineData(false, "legacy-range", "420f")]
    [InlineData(true, "normal", "420f")]
    [InlineData(true, "short-uv", "420f")]
    public void NormalizedCameraStreamPreservesTimeAndFlagsAndRejectsShortChroma(bool separate, string scenario, string encoding)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        uint code = separate ? V4l2Nv12.Separate : V4l2Nv12.Contiguous;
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
