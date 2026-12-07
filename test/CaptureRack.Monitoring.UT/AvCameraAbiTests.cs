using System.Runtime.InteropServices;
using CaptureRack.Camera;
using CaptureRack.Camera.MacOS;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

[Trait("Category", "PlatformIntegration")]
public sealed class AvCameraAbiTests
{
    public static bool Simulated => OperatingSystem.IsLinux() &&
        Environment.GetEnvironmentVariable("CAPTURERACK_TEST_AV_CAMERA_ABI") == "1";

    private delegate void DropFrame();

    [Fact(Skip = "Requires the isolated Linux camera ABI fixture.", SkipUnless = nameof(Simulated))]
    public void PairedInspectionRetainsVideoWhenPcmIsMissingAndRecoversOnTheNextSession()
    {
        var mode = new CameraInspectorMode(0, 1, 0x32767579, "2vuy", new CameraSize(1280, 720), new FrameInterval(1, 25));
        var mic = new CaptureRack.Audio.PcmInputDevice("mic-B", "Microphone", 48000, 2, 16);
        var bridge = NativeLibrary.Load("libCaptureRackAvCamera.so");
        try
        {
            var pause = Marshal.GetDelegateForFunctionPointer<PauseAudio>(NativeLibrary.GetExport(bridge, "fixture_audio_pause"));
#pragma warning disable CA1416 // This isolated fixture exports the macOS bridge ABI.
            var drop = Marshal.GetDelegateForFunctionPointer<DropFrame>(NativeLibrary.GetExport(bridge, "fixture_camera_drop"));
            CameraFormatCheck Inspect() => CameraFormatCheck.Inspect((fmt, video, pcm, error, dropped, stop) =>
                AvCameraStream.RunPackets("B", mode, fmt, video, dropped, stop, mic, pcm, error),
                mic, true, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken, reportsVideoOutputDrops: true);
#pragma warning restore CA1416
            drop();
            pause(1);
            CameraFormatCheck missing;
            try { missing = Inspect(); }
            finally { pause(0); }
            Assert.Null(missing.Failure);
            Assert.True(missing.Sample?.Complete);
            Assert.Equal("Camera inspection timed out.", missing.AudioFailure);
            Assert.Null(missing.NegotiatedAudio);
            var restored = Inspect();
            Assert.Equal(1L, missing.VideoOutputDrops);
            Assert.Equal(0L, restored.VideoOutputDrops);
            Assert.Null(restored.Failure);
            Assert.Null(restored.AudioFailure);
            Assert.True(restored.Sample?.Complete);
            Assert.Equal(mic.Format, restored.NegotiatedAudio);
            Assert.Equal(1920, restored.AudioSample?.Frames);
            Assert.Equal(7680, restored.AudioSample?.Bytes);
        }
        finally { NativeLibrary.Free(bridge); }
    }

    [Fact(Skip = "Requires the isolated Linux camera ABI fixture.", SkipUnless = nameof(Simulated))]
    public void OpaqueCameraReportsSizeAndTimingAlongsideActualPcm()
    {
        var mode = new CameraInspectorMode(0, 5, 0x5a5a5a5a, "ZZZZ", new(1280, 720), new(1, 25));
        var mic = new CaptureRack.Audio.PcmInputDevice("mic-B", "Microphone", 48000, 2, 16);
#pragma warning disable CA1416 // The fixture provides the AVFoundation callback ABI.
        var check = CameraFormatCheck.Inspect((fmt, video, pcm, error, dropped, stop) =>
            AvCameraStream.RunPackets("B", mode, fmt, video, dropped, stop, mic, pcm, error, inspectPackets: true),
            mic, true, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
#pragma warning restore CA1416
        Assert.Null(check.Failure);
        Assert.Null(check.AudioFailure);
        Assert.True(check.Negotiated!.UnknownLayout);
        Assert.Null(check.Sample!.PictureComplete);
        Assert.Equal(13, check.Sample.Bytes);
        Assert.Equal(TimeSpan.Zero, check.Sample.Start);
        Assert.Equal(1920, check.AudioSample!.Frames);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PauseAudio(int paused);

    [Fact(Skip = "Requires the isolated Linux camera ABI fixture.", SkipUnless = nameof(Simulated))]
    public async Task RetiresCallbacksAndKeepsTheDriverDropOnTheCorrectClip()
    {
        var folder = Directory.CreateTempSubdirectory();
        var fixture = NativeLibrary.Load("libCaptureRackAvCamera.so");
        try
        {
            var dropFrame = Marshal.GetDelegateForFunctionPointer<DropFrame>(NativeLibrary.GetExport(fixture, "fixture_camera_drop"));
            var token = TestContext.Current.CancellationToken;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            stop.CancelAfter(TimeSpan.FromSeconds(15));
            var mode = new CameraInspectorMode(0, 1, 0x32767579, "2vuy", new CameraSize(1280, 720), new FrameInterval(1, 25));
            List<CameraPacketRecording> clips = [];
            CameraPacketRecording? writer = null;
            int frames = 0, drops = 0;
            // The isolated test process loads a C fixture with the macOS bridge ABI.
#pragma warning disable CA1416
            await Task.Run(() => AvCameraStream.Run("B", mode, f => Assert.Equal("UYVY", f.Encoding),
                (sample, _, _) =>
                {
                    if (frames is 1 or 12)
                    {
                        writer = CameraPacketRecording.StartPackedVideo(Path.Combine(folder.FullName, frames + ".mkv"),
                            "AVFoundation", "camera", "UYVY", 1280, 720, 400000, 0, new RecordingEncoding(), default);
                        writer.ReportDriverDrops(0);
                        clips.Add(writer);
                    }
                    writer?.Accept(true, sample);
                    if (frames == 3) dropFrame();
                    if (frames is 9 or 18)
                    {
                        writer!.Complete();
                        writer = null;
                    }
                    if (++frames == 21) stop.Cancel();
                }, () => writer!.ReportDriverDrops(++drops), stop.Token), token);
#pragma warning restore CA1416
            Assert.Equal(21, frames);
            Assert.Equal(1, drops);
            Assert.Equal(2, clips.Count);
            var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
            {
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
            };
            for (int i = 0; i < clips.Count; i++)
            {
                var path = await clips[i].Completion.WaitAsync(TimeSpan.FromSeconds(10), token);
                var json = await File.ReadAllTextAsync(NativeCaptureReport.PathFor(path), token);
                var report = System.Text.Json.JsonSerializer.Deserialize<NativeCaptureReport>(json, options)!;
                Assert.Equal(i == 0 ? 9 : 7, report.VideoCounts.WrittenPackets);
                Assert.Equal(i == 0 ? 1 : 0, report.DriverDroppedVideoFrames);
                Assert.Equal(report.DriverDroppedVideoFrames, report.VideoCounts.Discontinuities);
                Assert.Equal(0, report.WriterRejectedPackets);
            }
        }
        finally
        {
            NativeLibrary.Free(fixture);
            folder.Delete(true);
        }
    }

    [Fact(Skip = "Requires the isolated Linux camera ABI fixture.", SkipUnless = nameof(Simulated))]
    public void SelectedMicrophoneDeliversInterleavedStereoAndDisconnectLeavesTheVideoRunning()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        var mode = new CameraInspectorMode(0, 1, 0x32767579, "2vuy", new CameraSize(1280, 720), new FrameInterval(1, 25));
        long? videoTime = null;
        int frames = 0, packets = 0, failures = 0;
        var bridge = NativeLibrary.Load("libCaptureRackAvCamera.so");
        try
        {
            var pause = Marshal.GetDelegateForFunctionPointer<PauseAudio>(NativeLibrary.GetExport(bridge, "fixture_audio_pause"));
            var disconnect = Marshal.GetDelegateForFunctionPointer<DropFrame>(NativeLibrary.GetExport(bridge, "fixture_audio_disconnect"));
#pragma warning disable CA1416 // The fixture implements the macOS ABI.
            AvCameraStream.Run("B", mode, _ => { }, (sample, _, _) =>
            {
                videoTime = sample.StartTime!.Value.Ticks;
                ++frames;
                if (frames == 2) pause(1);
                if (frames == 5) pause(0);
                if (frames == 10) stop.Cancel();
            }, () => { }, stop.Token, new("mic-B", "Microphone", 48000, 2, 16), sample =>
            {
                Assert.NotInRange(frames, 2, 4);
                Assert.Equal(100000L, sample.StartTime!.Value.Ticks - videoTime);
                Assert.Equal(400000L, (sample.EndTime - sample.StartTime)!.Value.Ticks);
                var pcm = MemoryMarshal.Cast<byte, short>(sample.Bytes);
                Assert.Equal(3840, pcm.Length);
                for (int i = 0; i < 1920; i++)
                {
                    Assert.Equal(i - 960, pcm[i * 2]);
                    Assert.Equal(8192 - i, pcm[i * 2 + 1]);
                }
                if (++packets == 3) disconnect();
            }, error => { Assert.Contains("disconnected", error.Message); ++failures; });
#pragma warning restore CA1416
            Assert.Equal((10, 3, 1), (frames, packets, failures));
        }
        finally { NativeLibrary.Free(bridge); }
    }

    [Fact(Skip = "Requires the isolated Linux camera ABI fixture.", SkipUnless = nameof(Simulated))]
    public void ConfigurationErrorsAndManagedCallbackFailuresReleaseTheSession()
    {
        var mode = new CameraInspectorMode(0, 1, 0x32767579, "2vuy", new CameraSize(1280, 720), new FrameInterval(1, 25));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(10));
        var failure = new InvalidDataException("test callback rejected this sample");
#pragma warning disable CA1416 // The fixture implements the platform ABI on Linux.
        Assert.Throws<IOException>(() => AvCameraStream.Run("missing", mode, _ => { }, (_, _, _) => { }, () => { }, stop.Token));
        Assert.Same(failure, Assert.Throws<InvalidDataException>(() => AvCameraStream.Run("B", mode, _ => { },
            (_, _, _) => throw failure, () => { }, stop.Token)));
        int frames = 0;
        AvCameraStream.Run("B", mode, _ => { }, (_, _, _) =>
        {
            ++frames;
            stop.Cancel();
        }, () => { }, stop.Token);
#pragma warning restore CA1416
        Assert.Equal(1, frames);
    }
}
