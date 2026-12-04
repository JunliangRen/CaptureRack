using System.Runtime.InteropServices;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.DeckLink.Capture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DeckLinkSdkTests
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Emit(DeckLinkNative.Samples delivery, int index, int noInput);

    [Fact]
    [Trait("Category", "PlatformIntegration")]
    public void UnixSdkBorrowedVideoAndPcmReachTwoSeparateMovies()
    {
        var path = Environment.GetEnvironmentVariable("CAPTURERACK_DECKLINK_FIXTURE");
        Assert.SkipWhen(string.IsNullOrEmpty(path), "Requires the Unix DeckLink SDK packet fixture.");
        var library = NativeLibrary.Load(path!);
        var folder = Directory.CreateTempSubdirectory("decklink-sdk-");
        using var preview = new PreviewFeed();
        VideoMode mode = new(1, "25 fps", 32, 8, 1, 25, 0);
        var callback = new CaptureCallback(preview, CapturePixelFormat.Uyvy, CaptureAudioFormat.Pcm16, mode, null, true);
        var recorder = new PreviewRecorder();
        recorder.Connect(callback);
        try
        {
            var emit = Marshal.GetDelegateForFunctionPointer<Emit>(NativeLibrary.GetExport(library, "cr_fixture_emit"));
            Assert.Equal(0, emit(callback.AcceptUnixSamples, 0, 0));
            foreach (int start in new[] { 1, 4 })
            {
                var target = Path.Combine(folder.FullName, start + ".mov");
                recorder.Start(target);
                Assert.Equal(0, emit(callback.AcceptUnixSamples, start, 1));
                Assert.Equal(0, emit(callback.AcceptUnixSamples, start + 1, 0));
                var clip = recorder.Finish();
                Assert.Null(clip.Error);
                Assert.Equal(1, clip.NoInputFrames);
                Assert.Equal(1, clip.VideoFrames);
                Assert.Equal(2, clip.AudioPackets);
                Assert.Equal(2, clip.Recording!.VideoFrames);
                Assert.Equal(3840, clip.Recording.AudioSampleFrames);
                Assert.Equal(0, clip.Recording.Timing!.VideoCorrections);
                Assert.Equal(0, clip.Recording.Timing.AudioDiscontinuities);
                var file = File.ReadAllBytes(target);
                int mdat = file.AsSpan().IndexOf("mdat"u8);
                Assert.True(mdat >= 0);
                const int pair = 32 * 8 * 2 + 1920 * 4;
                Assert.False(file.AsSpan(mdat + 12, pair).ContainsAnyExcept((byte)start));
                Assert.False(file.AsSpan(mdat + 12 + pair, pair).ContainsAnyExcept((byte)(start + 1)));
                Assert.Equal(0, emit(callback.AcceptUnixSamples, start + 2, 0));
                var live = callback.Snapshot(true);
                Assert.True(live.CanStartRecording);
                Assert.Equal((start + 2) * 1920L, live.AudioTime);
                Assert.Equal((start + 2) * 1920L, live.VideoTime);
            }
        }
        finally
        {
            recorder.Disconnect();
            NativeLibrary.Free(library);
            folder.Delete(true);
        }
    }

    private static readonly VideoMode Mode = new(1, "25 fps", 32, 8, 1, 25, 0);
    private static CaptureDevice Device => new(0, "Fixture", "SDI", "Embedded", [Mode], true, true, [], [], false);

    [Theory]
    [InlineData("video", "video")]
    [InlineData("audio", "video,32x8,16x8,32x2,16x2,-video")]
    [InlineData("attach", "video,32x8,16x8,32x2,attach,-audio,-video")]
    [InlineData("start", "video,32x8,16x8,32x2,attach,start,detach,-audio,-video")]
    [InlineData("", "video,32x8,16x8,32x2,attach,start,stop,detach,-audio,-video")]
    public void FailedStartUnwindsOnlyEnabledSdkResources(string failure, string expected)
    {
        using var preview = new PreviewFeed();
        var input = new StreamInput(failure);
        CaptureStats Run() => DeckLinkCapture.RunCapture(input, Device, null, TimeSpan.Zero, (_, _) => { },
            preview, CapturePixelFormat.Uyvy, null, CaptureAudioFormat.Pcm16, new PreviewRecorder(), null, 8,
            TestContext.Current.CancellationToken);
        if (failure.Length != 0)
            Assert.Throws<COMException>(Run);
        else
        {
            var result = Run();
            Assert.Equal(CaptureAudioFormat.Pcm32, result.InputAudioFormat);
            Assert.Equal(2U, result.AudioChannels);
        }
        Assert.Equal(expected.Split(','), input.Calls);
    }

    private sealed class StreamInput(string failure) : IDeckLinkStreamInput
    {
        internal readonly List<string> Calls = [];
        public uint DetectedMode => Mode.Id;
        public bool? SignalLocked => null;
        private int Call(string step)
        {
            Calls.Add(step);
            return step == failure ? -1 : 0;
        }
        public int EnableVideoInput(uint mode, uint format, uint flags)
        {
            Assert.Equal(Mode.Id, mode);
            Assert.Equal(1U, flags);
            return Call("video");
        }
        public int EnableAudioInput(uint rate, uint depth, uint channels)
        {
            Assert.Equal(48000U, rate);
            Calls.Add($"{depth}x{channels}");
            return channels == 2 && failure != "audio" ? 0 : -1;
        }
        public int SetCallback(CaptureCallback? callback) => Call(callback == null ? "detach" : "attach");
        public int StartStreams() => Call("start");
        public int StopStreams() => Call("stop");
        public int DisableAudioInput() => Call("-audio");
        public int DisableVideoInput() => Call("-video");
    }
}
