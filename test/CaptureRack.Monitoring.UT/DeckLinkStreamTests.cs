using System.Runtime.InteropServices;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.DeckLink.Capture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DeckLinkStreamTests
{
    private static readonly VideoMode Mode = new(1, "Fixture", 48, 8, 1001, 30000, 0);

    [Theory]
    [InlineData(CapturePixelFormat.Uyvy, 2, CaptureAudioFormat.Pcm16)]
    [InlineData(CapturePixelFormat.V210, 8, CaptureAudioFormat.Pcm32)]
    [InlineData(CapturePixelFormat.Uyvy, 16, CaptureAudioFormat.Pcm32)]
    public void TwoClipsKeepTheExpectedBytesAndClocksAfterTheSdkReusesItsBuffers(
        CapturePixelFormat pixel, int channels, CaptureAudioFormat depth)
    {
        var folder = Directory.CreateTempSubdirectory("decklink-stream-");
        using var preview = new PreviewFeed();
        var callback = new CaptureCallback(preview, pixel, depth, Mode, null, true, audioChannels: (uint)channels);
        var recorder = new PreviewRecorder();
        recorder.Connect(callback);
        using var storage = new Storage(pixel, depth, channels);
        void Emit(int n, bool noInput = false) =>
            callback.AcceptSamples<Frame, Audio>(new(storage, n, noInput), new(storage, n));
        try
        {
            Assert.False(callback.Snapshot(false).CanStartRecording);
            Emit(0);
            foreach (var first in new[] { 1, 4 })
            {
                var path = Path.Combine(folder.FullName, first + ".mov");
                recorder.Start(path);
                List<byte> expected = [];
                for (var n = first; n < first + 2; n++)
                {
                    Array.Fill(storage.Video, (byte)(n + 32));
                    Array.Fill(storage.Pcm, (byte)n);
                    Emit(n, noInput: n == first);
                    for (var row = 0; row < Mode.Height; row++)
                        expected.AddRange(storage.Video.AsSpan(row * storage.Stride, storage.Stride - 8).ToArray());
                    expected.AddRange(storage.Pcm);
                    Array.Clear(storage.Video);
                    Array.Clear(storage.Pcm);
                }
                var clip = recorder.Finish();
                Assert.Null(clip.Error);
                Assert.Equal(1, clip.NoInputFrames);
                Assert.Equal(1, clip.VideoFrames);
                Assert.Equal(2, clip.AudioPackets);
                Assert.Equal(0, clip.MissingVideoFrames);
                Assert.Equal(0, clip.TimestampRegressions);
                Assert.Equal(2, clip.Recording!.VideoFrames);
                Assert.Equal(32, clip.Recording.AudioSampleFrames);
                Assert.Equal((uint)channels, clip.Recording.AudioChannels);
                Assert.Equal(0, clip.Recording.Timing!.VideoCorrections);
                var file = File.ReadAllBytes(path);
                var mdat = file.AsSpan().IndexOf("mdat"u8);
                Assert.True(mdat >= 0);
                Assert.Equal(expected.ToArray(), file.AsSpan(mdat + 12, expected.Count).ToArray());
                var before = callback.Snapshot(true);
                Emit(first + 2);
                var after = callback.Snapshot(true);
                Assert.Equal(before.VideoFrames + 1, after.VideoFrames);
                Assert.Equal(before.AudioPackets + 1, after.AudioPackets);
                Assert.True(after.CanStartRecording);
                Assert.Equal((first + 2) * 16L, after.AudioTime);
            }
            Assert.Equal(7, storage.Reads);
            Assert.Equal(storage.Reads, storage.Releases);
        }
        finally
        {
            recorder.Disconnect();
            folder.Delete(true);
        }
    }

    [Fact]
    public void UnreadableLossAndReadFailureReleaseAccessAndPreserveFirstError()
    {
        using var preview = new PreviewFeed();
        var callback = new CaptureCallback(preview, CapturePixelFormat.Uyvy, CaptureAudioFormat.Pcm16, Mode, null, true);
        using var storage = new Storage(CapturePixelFormat.Uyvy, CaptureAudioFormat.Pcm16, 2) { FailRead = true };
        callback.AcceptSamples<Frame, Audio>(new(storage, 0, true), new(storage, 0));
        var loss = callback.Snapshot(true);
        Assert.Null(loss.Error);
        Assert.Equal(1, loss.UnreadableNoInputFrames);
        Assert.Equal(1, loss.AudioPackets);
        Assert.False(loss.CanStartRecording);
        callback.AcceptSamples<Frame, Audio>(new(storage, 1, false), new(storage, 1));
        storage.FailRead = false;
        callback.AcceptSamples<Frame, Audio>(new(storage, 2, false), new(storage, 2));
        var failed = callback.Snapshot(true);
        Assert.Equal("missing bytes", failed.Error);
        Assert.Equal(1, failed.AudioPackets);
        Assert.Equal(2, storage.Reads);
        Assert.Equal(2, storage.Releases);
    }

    [Fact]
    public void AutomaticModeStopsBothTracksAtTheLastFrameInTheOriginalMode()
    {
        var folder = Directory.CreateTempSubdirectory("decklink-format-change-");
        using var preview = new PreviewFeed();
        var callback = new CaptureCallback(preview, CapturePixelFormat.Uyvy, CaptureAudioFormat.Pcm16, Mode, null, true);
        var recorder = new PreviewRecorder();
        recorder.Connect(callback);
        using var storage = new Storage(CapturePixelFormat.Uyvy, CaptureAudioFormat.Pcm16, 2);
        try
        {
            callback.AcceptSamples<Frame, Audio>(new(storage, 0, false), null);
            recorder.Start(Path.Combine(folder.FullName, "first.mov"));
            callback.AcceptSamples<Frame, Audio>(new(storage, 1, false), new(storage, 1));
            callback.ObserveDetectedMode(2);
            callback.AcceptSamples<Frame, Audio>(new(storage, 2, false), new(storage, 2));
            Assert.False(callback.TryBeginModeChange());
            var clip = recorder.Finish();
            Assert.True(clip.RecordingModeChanged);
            Assert.Equal(1, clip.Recording!.VideoFrames);
            Assert.Equal(16, clip.Recording.AudioSampleFrames);
            Assert.True(callback.TryBeginModeChange());
            Assert.Equal(2U, callback.Snapshot(false).NextMode);
        }
        finally
        {
            recorder.Disconnect();
            folder.Delete(true);
        }
    }

    [Fact]
    public void AFileClaimedWhileRecordingPreservesBothTheDestinationAndFinalizedMovie()
    {
        var folder = Directory.CreateTempSubdirectory("decklink-name-collision-");
        try
        {
            var path = Path.Combine(folder.FullName, "clip.mov");
            using var source = new Storage(CapturePixelFormat.Uyvy, CaptureAudioFormat.Pcm16, 2);
            using (var writer = new MovRecording(path, Mode, source.Pixel, CaptureAudioFormat.Pcm16))
            {
                writer.SubmitVideo(source.VideoBytes, Mode.Width, Mode.Height, source.Stride, 0, Mode.FrameDuration);
                File.WriteAllText(path, "another recording");
                var error = Assert.Throws<IOException>(() => writer.Finish());
                Assert.Contains("MOV was finalized", error.Message);
            }
            Assert.Equal("another recording", File.ReadAllText(path));
            var saved = Assert.Single(folder.EnumerateFiles("*.partial"));
            Assert.True(File.ReadAllBytes(saved.FullName).AsSpan().IndexOf("moov"u8) >= 0);
        }
        finally { folder.Delete(true); }
    }

    private sealed class Storage(CapturePixelFormat pixel, CaptureAudioFormat depth, int channels) : IDisposable
    {
        internal readonly int Stride = DeckLinkCapture.StoredRowBytes(Mode.Width, pixel) + 8;
        internal readonly byte[] Video = new byte[(DeckLinkCapture.StoredRowBytes(Mode.Width, pixel) + 8) * Mode.Height];
        internal readonly byte[] Pcm = new byte[16 * (int)depth / 8 * channels];
        internal CapturePixelFormat Pixel => pixel;
        internal int Reads, Releases;
        internal bool FailRead;
        private GCHandle videoPin, audioPin;
        internal IntPtr VideoBytes => Pin(ref videoPin, Video);
        internal IntPtr AudioBytes => Pin(ref audioPin, Pcm);
        private static IntPtr Pin(ref GCHandle handle, byte[] bytes)
        {
            if (!handle.IsAllocated) handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            return handle.AddrOfPinnedObject();
        }
        public void Dispose()
        {
            if (videoPin.IsAllocated) videoPin.Free();
            if (audioPin.IsAllocated) audioPin.Free();
        }
    }

    private readonly struct Frame(Storage storage, int index, bool noInput) : IInputVideoFrame
    {
        public uint GetFlags() => noInput ? 1U << 31 : 0;
        public uint GetPixelFormat() => (uint)storage.Pixel;
        public int GetWidth() => Mode.Width;
        public int GetHeight() => Mode.Height;
        public int GetRowBytes() => storage.Stride;
        public int GetStreamTime(out long time, out long duration, long scale)
        {
            time = index * Mode.FrameDuration * scale / Mode.TimeScale;
            duration = Mode.FrameDuration * scale / Mode.TimeScale;
            return 0;
        }
        public void BeginRead() => storage.Reads++;
        public (IntPtr Bytes, ulong Length) GetBuffer() => storage.FailRead
            ? throw new InvalidOperationException("missing bytes") : (storage.VideoBytes, (ulong)storage.Video.Length);
        public void EndRead() => storage.Releases++;
    }

    private readonly struct Audio(Storage storage, int index) : IInputAudioPacket
    {
        public int GetSampleFrameCount() => 16;
        public int GetPacketTime(out long time, long scale) { time = index * 16L * scale / 48000; return 0; }
        public int GetBytes(out IntPtr bytes) { bytes = storage.AudioBytes; return 0; }
    }
}
