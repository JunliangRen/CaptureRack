using CaptureRack.Audio;
using System.Diagnostics;
using CaptureRack.DeckLink.Capture;
using CaptureRack.Monitoring.TestSignals;

namespace CaptureRack.DeckLink;

// The generator uses the same sample consumer and MOV writer as hardware capture.
public static class TestSignal
{
    public const string BackendId = "builtin.test-signal";
    public const CapturePixelFormat PixelFormat = CapturePixelFormat.V210;
    public const CaptureAudioFormat AudioFormat = CaptureAudioFormat.Pcm16;
    public static VideoMode Mode { get; } = new(0x6E747363, "525i59.94 NTSC", TestSignalGenerator.Width, TestSignalGenerator.Height,
        TestSignalGenerator.FrameDuration, TestSignalGenerator.TimeScale, TestSignalGenerator.FieldDominance);

    public static CaptureStats Run(TestSignalScenario scenario, PreviewFeed feed, PreviewRecorder recorder,
        LocalAudioMonitor? audioMonitor, Action<DeckLinkProgress> progress, CancellationToken cancellation)
    {
        using var session = new Session(scenario, feed, recorder, audioMonitor);
        var clock = Stopwatch.StartNew();
        var nextProgress = TimeSpan.Zero;
        var readAudio = !recorder.ReadAudioFromUi;
        for (long index = 0; !cancellation.IsCancellationRequested; index++)
        {
            var target = TimeSpan.FromSeconds(index * (double)Mode.FrameDuration / Mode.TimeScale);
            var remaining = target - clock.Elapsed;
            if (remaining > TimeSpan.Zero && cancellation.WaitHandle.WaitOne(remaining))
                break;

            session.Emit(index);
            if (clock.Elapsed >= nextProgress)
            {
                progress(new(Mode, session.Snapshot(readAudio)));
                nextProgress = clock.Elapsed + TimeSpan.FromMilliseconds(100);
            }
        }

        return session.Snapshot(readAudio);
    }

    internal sealed class Session : IDisposable
    {
        private readonly PreviewFeed feed;
        private readonly PreviewRecorder recorder;
        private readonly CaptureCallback callback;
        private readonly TestSignalGenerator generator;
        private readonly GeneratedVideo video;
        private readonly GeneratedAudio audio;

        internal Session(TestSignalScenario scenario, PreviewFeed feed, PreviewRecorder recorder,
            LocalAudioMonitor? audioMonitor = null, Action? beforeWrite = null)
        {
            this.feed = feed;
            this.recorder = recorder;
            generator = new(scenario);
            video = new(generator);
            audio = new(generator);
            // Require a readable frame before opening the MOV, even though the mode is fixed.
            callback = new(feed, PixelFormat, AudioFormat, Mode, null, automaticMode: true, audioMonitor?.Monitor,
                signalClock: () => generator.Elapsed, audioChannels: (uint)generator.Channels, testSignal: generator)
            {
                BeforeTestSignalWrite = beforeWrite
            };
            callback.UseMonitoringAudioFormat(CaptureAudioFormat.Pcm32);
            recorder.Connect(callback);
        }

        internal void Emit(long index)
        {
            generator.Render(index);
            callback.AcceptManagedSamples(generator.HasVideo ? video : null, audio);
            feed.ConvertLatest(lumaScaleBits: 10, Mode.PreviewFieldInterval);
        }

        internal CaptureStats Snapshot(bool readAudio = true) => callback.Snapshot(publishMonitor: true, readAudio: readAudio);

        public void Dispose() => recorder.Disconnect();
    }

    private sealed class GeneratedVideo(TestSignalGenerator generator) : IDeckLinkVideoInputFrame, IDeckLinkVideoBuffer
    {
        public int GetWidth() => Mode.Width;
        public int GetHeight() => Mode.Height;
        public int GetRowBytes() => TestSignalGenerator.RowBytes;
        public uint GetPixelFormat() => (uint)PixelFormat;
        public uint GetFlags() => generator.NoInput ? 1u << 31 : 0;
        public int GetTimecode(uint format, out IntPtr timecode) { timecode = 0; return 1; }
        public int GetAncillaryData(out IntPtr buffer) { buffer = 0; return 1; }
        public int GetStreamTime(out long time, out long duration, long scale)
        {
            time = (long)((Int128)generator.FrameIndex * Mode.FrameDuration * scale / Mode.TimeScale);
            duration = Mode.FrameDuration * scale / Mode.TimeScale;
            return 0;
        }

        public unsafe int GetBytes(out IntPtr bytes)
        {
            fixed (byte* pointer = generator.VideoBytes)
                bytes = (IntPtr)pointer;
            return 0;
        }

        public int GetSize(out ulong size) { size = (ulong)generator.VideoBytes.Length; return 0; }
        public int StartAccess(uint flags) => 0;
        public int EndAccess(uint flags) => 0;
    }

    private sealed class GeneratedAudio(TestSignalGenerator generator) : IDeckLinkAudioInputPacket
    {
        public int GetSampleFrameCount() => generator.AudioSampleFrames;
        public unsafe int GetBytes(out IntPtr bytes)
        {
            fixed (int* pointer = generator.AudioSamples)
                bytes = (IntPtr)pointer;
            return 0;
        }

        public int GetPacketTime(out long time, long scale)
        {
            time = (long)((Int128)generator.AudioTimestamp * scale / TestSignalGenerator.SampleRate);
            return 0;
        }
    }
}
