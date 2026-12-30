using CaptureRack.Audio;
using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using CaptureRack.Core;
using CaptureRack.Monitoring.TestSignals;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Recording.Matroska;
using CaptureRack.Recording.QuickTime;

namespace CaptureRack.DeckLink;

public sealed record RecordingResult(string Path, int VideoFrames, long AudioSampleFrames,
    VideoMode Mode, CapturePixelFormat VideoFormat, CaptureAudioFormat AudioFormat)
{
    public uint AudioChannels { get; init; } = CaptureAudio.Channels;
    public RecordingTiming? Timing { get; init; }
    public bool Deinterlaced { get; init; }
}

internal sealed class MovRecording : IDisposable
{
    private readonly string path;
    private readonly string stagingPath;
    private readonly VideoMode mode;
    private readonly int rowBytes;
    private readonly int audioFrameBytes;
    private readonly uint audioChannels;
    private readonly CaptureAudioFormat audioFormat;
    private readonly BlockingCollection<Packet> packets = new(16);
    private readonly TestSignalWriter? signalWriter;
    private readonly Channel<Packet>? encodedPackets;
    private readonly Task<RecordingResult> writer;
    private readonly LiveEncodedRecording? liveEncoder;
    private string? interruption;
    private bool finalized;

    public long VideoTimeScale => mode.TimeScale;
    internal bool IsSoftware { get; }
    internal bool PairsTestSignal => signalWriter is not null;
    internal event Action<NativeContainerAttempt>? ContainerAttempted;
    internal string? RetainedPath => IsSoftware ? liveEncoder!.RetainedPath :
        finalized && File.Exists(stagingPath) ? stagingPath : null;
    internal int PendingPackets => signalWriter?.PendingPackets ?? encodedPackets?.Reader.Count ?? packets.Count;

    public MovRecording(string outputPath, VideoMode mode, CapturePixelFormat format, CaptureAudioFormat audioFormat,
        RecordingEncoding? encoding = null, Action? beforeWrite = null, uint audioChannels = CaptureAudio.Channels,
        bool testSignal = false)
    {
        path = Path.GetFullPath(outputPath);
        IsSoftware = encoding?.IsSoftware == true;
        var extension = IsSoftware ? ".mkv" : ".mov";
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Recording output must end in {extension}.");
        if (File.Exists(path))
            throw new IOException("The output MOV already exists. Pick a new file name.");
        if (mode.Width % 2 != 0)
            throw new InvalidOperationException("Uncompressed 4:2:2 MOV requires an even video width.");

        this.mode = mode;
        this.audioFormat = audioFormat;
        this.audioChannels = audioChannels;
        audioFrameBytes = CaptureAudio.BytesPerFrame(audioFormat, audioChannels);
        rowBytes = DeckLinkCapture.StoredRowBytes(mode.Width, format);
        stagingPath = Path.Combine(Path.GetDirectoryName(path)!, $".capturerack-{Guid.NewGuid():N}.partial");

        FileStream? stream = null;
        try
        {
            if (IsSoftware)
            {
                var video = NativeVideoTrack.FromQuickTime(mode.ToMovieFormat(format, checked(rowBytes * mode.Height)));
                var audio = new NativePcmTrack(48000, (int)audioChannels, (int)audioFormat, audioFrameBytes);
                liveEncoder = new LiveEncodedRecording(path, encoding!, video, audio, beforeEncoderWrite: beforeWrite);
                if (testSignal)
                {
                    signalWriter = new(TestSignalWriter.EncodedQueueCapacity, audioFormat, liveEncoder.CaptureDiagnostics);
                    writer = signalWriter.Start(() => WriteEncodedSignal(liveEncoder, format));
                }
                else
                {
                    encodedPackets = Channel.CreateBounded<Packet>(new BoundedChannelOptions(16) { SingleReader = true });
                    writer = Task.Run(() => WriteEncoded(liveEncoder, format));
                }
                return;
            }
            // Reserve the file before asking the SDK to start sending frames.
            stream = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                1024 * 1024, FileOptions.SequentialScan);
            RecordingResult Drain() => WriteMovie(stream, format, audioFormat, beforeWrite);
            if (testSignal)
                signalWriter = new(TestSignalWriter.MovieQueueCapacity, audioFormat, null);
            writer = signalWriter is null ? Task.Run(Drain) : signalWriter.Start(Drain);
        }
        catch
        {
            stream?.Dispose();
            liveEncoder?.Dispose();
            packets.Dispose();
            throw;
        }
    }

    public void SubmitVideo(IntPtr bytes, int width, int height, int stride, long time, long duration, VideoSignal signal = VideoSignal.Unknown)
    {
        if (width != mode.Width || height != mode.Height || stride < rowBytes)
            throw new InvalidOperationException("The captured frame geometry changed during recording.");

        liveEncoder?.CaptureDiagnostics.ObserveVideo(time, mode.FrameDuration);

        var length = checked(rowBytes * height);
        var data = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            if (stride == rowBytes)
                Marshal.Copy(bytes, data, 0, length);
            else
                for (var row = 0; row < height; row++)
                    Marshal.Copy(IntPtr.Add(bytes, row * stride), data, row * rowBytes, rowBytes);

            Enqueue(new Packet(data, length, time, duration, 0, signal));
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(data);
            throw;
        }
    }

    public unsafe void SubmitAudio(IntPtr bytes, int sampleFrames, long time, CaptureAudioFormat inputFormat,
        VideoSignal signal = VideoSignal.Unknown)
    {
        var length = checked(sampleFrames * audioFrameBytes);
        var data = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            if (inputFormat == audioFormat)
            {
                Marshal.Copy(bytes, data, 0, length);
            }
            else if (inputFormat == CaptureAudioFormat.Pcm32 && audioFormat == CaptureAudioFormat.Pcm16)
            {
                var source = new ReadOnlySpan<int>((void*)bytes, length / sizeof(short));
                QuickTimeMovie.CopyPcm16(source, data.AsSpan(0, length));
            }
            else
            {
                throw new InvalidOperationException("Unsupported PCM input and output format combination.");
            }
            Enqueue(new Packet(data, length, time, 0, sampleFrames, signal));
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(data);
            throw;
        }
    }

    internal void SubmitTestSignal(TestSignalGenerator source, VideoSignal signal)
    {
        if (signalWriter is null || source.Channels != audioChannels || source.AudioSampleFrames == 0)
            throw new InvalidOperationException("Invalid test signal for the recording writer.");

        CheckWriter();
        if (!signalWriter.TryOffer(source, signal, source.Elapsed))
        {
            // A closed worker and a full queue are distinct. Keep the first rejected
            // generator index even if the encoder also fails before the UI stops.
            var reason = signalWriter.Rejection;
            if (reason == null) CheckWriter();
            signalWriter.Complete();
            throw new IOException(reason ?? TestSignalWriter.QueueFullError(source.FrameIndex));
        }
    }

    private void Enqueue(Packet packet)
    {
        CheckWriter();
        var added = liveEncoder is null
            ? packets.TryAdd(packet)
            : liveEncoder.CaptureDiagnostics.TryEnqueue(encodedPackets!.Writer, packet, packet.Length, packet.AudioSamples == 0);
        if (!added)
            QueueFull();
    }

    private void QueueFull()
    {
        var message = IsSoftware
            ? "The software recording queue filled. The encoder or storage did not keep up with capture."
            : "Storage did not keep up with the uncompressed capture. Recording stopped.";
        if (IsSoftware)
        {
            Interlocked.CompareExchange(ref interruption, message, null);
            CompleteQueue();
        }
        throw new IOException(message);
    }

    private void CompleteQueue()
    {
        if (signalWriter is not null)
            signalWriter.Complete();
        else if (encodedPackets is null)
            packets.CompleteAdding();
        else
            liveEncoder!.CaptureDiagnostics.Complete(encodedPackets.Writer);
    }

    public void CheckWriter()
    {
        if (writer.IsFaulted)
            writer.GetAwaiter().GetResult();
        liveEncoder?.CheckHealth();
    }

    public RecordingResult Finish(string? captureError = null)
    {
        if (IsSoftware && captureError is not null)
            Interlocked.CompareExchange(ref interruption, captureError, null);
        CompleteQueue();
        var result = writer.GetAwaiter().GetResult();
        finalized = true;
        if (IsSoftware)
            return result;
        try
        {
            RecordingFile.Publish(stagingPath, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"The MOV was finalized and is still available at '{stagingPath}'. " +
                $"Publishing to '{path}' failed: {ex.Message}", ex);
        }
        return result;
    }

    private async Task<RecordingResult> WriteEncoded(LiveEncodedRecording live, CapturePixelFormat format)
    {
        using (live)
        {
            var timeline = new EncodedPacketTimeline();
            long audioSamples = 0;
            int videoFrames = 0;
            await foreach (var packet in live.CaptureDiagnostics.ReadAllAsync(encodedPackets!.Reader, static packet => packet.Length)
                .ConfigureAwait(false))
            {
                try
                {
                    var isVideo = packet.AudioSamples == 0;
                    var scale = isVideo ? mode.TimeScale : 48000;
                    var (start, end) = timeline.ClipTime(isVideo, packet.Time, isVideo ? packet.Duration : packet.AudioSamples, scale);
                    live.Write(isVideo, start, end, packet.Bytes.AsSpan(0, packet.Length));
                    if (isVideo) videoFrames++;
                    else audioSamples += packet.AudioSamples;
                }
                finally { ArrayPool<byte>.Shared.Return(packet.Bytes); }
            }
            return FinishEncoded(live, format, videoFrames, audioSamples);
        }
    }

    private RecordingResult WriteEncodedSignal(LiveEncodedRecording live, CapturePixelFormat format)
    {
        using (live)
        {
            var (videoFrames, audioSamples) = signalWriter!.DrainEncoded(live);
            if (videoFrames == 0 && audioSamples == 0 && Volatile.Read(ref interruption) is null)
                live.DiscardUnstarted();
            return FinishEncoded(live, format, videoFrames, audioSamples);
        }
    }

    private RecordingResult FinishEncoded(LiveEncodedRecording live, CapturePixelFormat format, int videoFrames, long audioSamples)
    {
        if (videoFrames == 0)
            throw new IOException("The recording received no video frames.");
        var error = Volatile.Read(ref interruption);
        if (error is not null)
            throw live.FinishInterrupted(error);
        live.Finish(progress: ContainerAttempted);
        return new(live.PublishedPath!, videoFrames, audioSamples, mode, format, audioFormat)
        {
            AudioChannels = audioChannels,
            Deinterlaced = live.Deinterlaced
        };
    }

    private RecordingResult WriteMovie(FileStream stream, CapturePixelFormat format, CaptureAudioFormat audioFormat,
        Action? beforeWrite)
    {
        using (stream)
        {
            var movie = new QuickTimeMovie(stream, mode.ToMovieFormat(format, checked(rowBytes * mode.Height)),
                (int)audioFormat, audioChannels);
            if (signalWriter is not null)
            {
                signalWriter.Drain(packet =>
                {
                    beforeWrite?.Invoke();
                    packet.WriteTo(movie);
                });
            }
            else
            {
                foreach (var packet in packets.GetConsumingEnumerable())
                {
                    try
                    {
                        beforeWrite?.Invoke();
                        if (packet.AudioSamples == 0)
                            movie.WriteVideo(packet.Bytes.AsSpan(0, packet.Length), packet.Time, packet.Duration, packet.Signal);
                        else
                            movie.WriteAudio(packet.Bytes.AsSpan(0, packet.Length), packet.Time, packet.AudioSamples, packet.Signal);
                    }
                    finally { ArrayPool<byte>.Shared.Return(packet.Bytes); }
                }
            }

            movie.Finish();
            stream.Flush(flushToDisk: true);
            return new RecordingResult(path, movie.VideoFrames, movie.AudioSamples, mode, format, audioFormat)
            {
                AudioChannels = audioChannels,
                Timing = movie.Timing
            };
        }
    }

    public void Dispose()
    {
        if (!finalized)
        {
            if (IsSoftware)
                Interlocked.CompareExchange(ref interruption, "Recording disposed before a clean stop.", null);
            CompleteQueue();
            try
            {
                writer.GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                // Capture or Finish owns reporting the original error.
            }

            if (encodedPackets is not null)
            {
                while (liveEncoder!.CaptureDiagnostics.TryDequeue(encodedPackets.Reader, static packet => packet.Length, out var packet))
                    ArrayPool<byte>.Shared.Return(packet.Bytes);
            }
            else
            {
                while (packets.TryTake(out var packet))
                    ArrayPool<byte>.Shared.Return(packet.Bytes);
            }
            File.Delete(stagingPath);
        }
        packets.Dispose();
    }

    private sealed record Packet(byte[] Bytes, int Length, long Time, long Duration, int AudioSamples,
        VideoSignal Signal);
}
