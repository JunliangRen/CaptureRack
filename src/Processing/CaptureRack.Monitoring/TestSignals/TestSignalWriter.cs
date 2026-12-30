using System.Buffers;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Recording;
using CaptureRack.Recording.QuickTime;

namespace CaptureRack.Monitoring.TestSignals;

internal sealed class TestSignalWriter
{
    internal const int MovieQueueCapacity = 16;
    // 2.14 s at 30000/1001 fps, up to 64 MiB of queued v210 and PCM.
    internal const int EncodedQueueCapacity = 64;

    private readonly object gate = new();
    private readonly Channel<Packet> queue;
    private readonly LiveEncodingDiagnostics? diagnostics;
    private readonly CaptureAudioFormat format;
    private bool closed;
    private string? rejection;

    internal string? Rejection => Volatile.Read(ref rejection);

    internal TestSignalWriter(int capacity, CaptureAudioFormat format, LiveEncodingDiagnostics? diagnostics)
    {
        this.format = format;
        this.diagnostics = diagnostics;
        queue = Channel.CreateBounded<Packet>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
    }

    internal static string QueueFullError(long frameIndex) =>
        $"The recording write queue filled at input frame {frameIndex}. Recording stopped.";

    internal int PendingPackets => queue.Reader.Count;

    // Wake independently of the thread pool even when background QC is busy.
    internal Task<T> Start<T>(Func<T> drain) => Task.Factory.StartNew(() =>
    {
        try { return drain(); }
        finally
        {
            Complete();
            while (TryTake(out var unused))
                ArrayPool<byte>.Shared.Return(unused.Bytes);
        }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    internal void Complete()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            queue.Writer.TryComplete();
            Monitor.Pulse(gate);
        }
    }

    internal bool TryOffer(TestSignalGenerator source, VideoSignal signal, TimeSpan elapsed)
    {
        var videoTime = source.FrameIndex * TestSignalGenerator.FrameDuration;
        int videoLength = source.VideoBytes.Length;
        var bytes = RentSamples(source, format, out int audioLength);
        try
        {
            var packet = new Packet(bytes, videoLength, audioLength, source.AudioSampleFrames, videoTime,
                source.AudioTimestamp, elapsed, signal);
            lock (gate)
            {
                if (closed) return false;
                if (videoLength > 0)
                    diagnostics?.ObserveVideo(videoTime, TestSignalGenerator.FrameDuration);
                var accepted = diagnostics?.TryEnqueue(queue.Writer, packet, packet.Size, videoLength > 0)
                    ?? queue.Writer.TryWrite(packet);
                if (!accepted)
                {
                    if (diagnostics != null)
                        Interlocked.CompareExchange(ref rejection, QueueFullError(source.FrameIndex), null);
                    return false;
                }
                bytes = null; // The worker now owns both tracks.
                Monitor.Pulse(gate);
                return true;
            }
        }
        finally
        {
            if (bytes is not null)
                ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    private bool TryTake(out Packet packet) => diagnostics is null
        ? queue.Reader.TryRead(out packet!)
        : diagnostics.TryDequeue(queue.Reader, static item => item.Size, out packet);

    // Keep a single origin for both tracks. Count the pair only after both writes
    // have returned, including the PCM-only ticks during a simulated video gap.
    internal (int VideoFrames, long AudioFrames) DrainEncoded(LiveEncodedRecording encoder, Action<Packet>? written = null)
    {
        var clock = new EncodedPacketTimeline();
        int videoFrames = 0;
        long audioFrames = 0;
        IOException interrupted;
        try
        {
            Drain(packet =>
            {
                packet.WriteTo(encoder, clock);
                if (packet.VideoLength > 0) videoFrames++;
                audioFrames += packet.AudioFrames;
                written?.Invoke(packet);
            });
            if (Rejection is not { } reason) return (videoFrames, audioFrames);
            interrupted = encoder.FinishInterrupted(reason);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException
            or InvalidDataException or OverflowException)
        {
            // A rejected tick precedes any error draining the already accepted pairs.
            if (Rejection is not { } first) throw;
            throw encoder.DrainFailure(first, error);
        }
        throw interrupted;
    }

    internal void Drain(Action<Packet> write)
    {
        while (true)
        {
            Packet packet;
            lock (gate)
            {
                while (!TryTake(out packet))
                {
                    if (closed) return;
                    Monitor.Wait(gate);
                }
            }
            // File I/O and encoding never hold the producer lock.
            try { write(packet); }
            finally { ArrayPool<byte>.Shared.Return(packet.Bytes); }
        }
    }

    // One rental per generator tick. A simulated video gap still carries a full PCM packet.
    private static byte[] RentSamples(TestSignalGenerator source, CaptureAudioFormat format, out int audioBytes)
    {
        var video = source.VideoBytes;
        var pcm = source.AudioSamples;
        audioBytes = format switch
        {
            CaptureAudioFormat.Pcm16 => pcm.Length * sizeof(short),
            CaptureAudioFormat.Pcm32 => pcm.Length * sizeof(int),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        var bytes = ArrayPool<byte>.Shared.Rent(video.Length + audioBytes);
        try
        {
            video.CopyTo(bytes);
            var audio = bytes.AsSpan(video.Length, audioBytes);
            if (format == CaptureAudioFormat.Pcm16)
                QuickTimeMovie.CopyPcm16(pcm, audio);
            else
                MemoryMarshal.AsBytes(pcm).CopyTo(audio);
            return bytes;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(bytes);
            throw;
        }
    }

    internal sealed record Packet(byte[] Bytes, int VideoLength, int AudioLength, int AudioFrames,
        long VideoTime, long AudioTime, TimeSpan Elapsed, VideoSignal Signal)
    {
        internal int Size => VideoLength + AudioLength;
        private ReadOnlySpan<byte> Video => Bytes.AsSpan(0, VideoLength);
        private ReadOnlySpan<byte> Audio => Bytes.AsSpan(VideoLength, AudioLength);

        internal void WriteTo(QuickTimeMovie movie)
        {
            if (VideoLength > 0)
                movie.WriteVideo(Video, VideoTime, TestSignalGenerator.FrameDuration, Signal);
            movie.WriteAudio(Audio, AudioTime, AudioFrames, Signal);
        }

        internal void WriteTo(LiveEncodedRecording encoder, EncodedPacketTimeline clock)
        {
            if (VideoLength > 0)
            {
                var (start, end) = clock.ClipTime(true, VideoTime, TestSignalGenerator.FrameDuration, TestSignalGenerator.TimeScale);
                encoder.Write(true, start, end, Video);
            }
            var (audioStart, audioEnd) = clock.ClipTime(false, AudioTime, AudioFrames, TestSignalGenerator.SampleRate);
            encoder.Write(false, audioStart, audioEnd, Audio);
        }
    }
}
