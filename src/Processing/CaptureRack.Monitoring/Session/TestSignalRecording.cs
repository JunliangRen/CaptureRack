using System.Buffers;
using System.Threading.Channels;
using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.TestSignals;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Recording.Matroska;
using CaptureRack.Recording.QuickTime;

namespace CaptureRack.Monitoring.Session;

public sealed record TestSignalRecordedClip(string Path, QcCaptureLog Capture)
{
    public Task<QcResult> RunQcAsync(CancellationToken cancellation = default, Action<QcStage>? stageChanged = null) =>
        Task.Run(() => QcReports.RunAsync(Path, Capture, cancellation: cancellation, stageChanged: stageChanged), CancellationToken.None);
}

/// <summary>One segment of a running receiver. Completion includes draining, finalization and publication.</summary>
public sealed class TestSignalRecording
{
    public static RecordingEncoding Ffv1Pcm { get; } = new(RecordingOutput.Ffv1, AudioCodec: RecordingAudioCodec.Pcm);

    private static readonly QuickTimeVideoFormat Format = new(TestSignalGenerator.Width, TestSignalGenerator.Height,
        TestSignalGenerator.FrameDuration, TestSignalGenerator.TimeScale, TestSignalGenerator.FieldDominance,
        (uint)CapturePixelFormat.V210, TestSignalGenerator.RowBytes * TestSignalGenerator.Height);

    private readonly Channel<Packet> queue;
    private readonly object writerGate = new();
    private readonly LiveEncodingDiagnostics? diagnostics;
    private readonly TestSignalScenario scenario;
    private readonly int channels;
    private readonly DateTimeOffset started = DateTimeOffset.UtcNow;
    private readonly TimeSpan startElapsed;
    private readonly FrameTimeline timeline = new(TestSignalGenerator.FrameDuration, TestSignalGenerator.TimeScale, keepSignalHistory: true);
    private DateTimeOffset stopped;
    private string? captureError;
    private long videoFrames, audioSampleFrames, noInputFrames, audioPackets;
    private TimeSpan elapsed;
    private bool closed;

    /// <summary>The requested destination. Use the completed clip's path for the published media and reports.</summary>
    public string Path { get; }
    /// <summary>After completion, identifies saved media even if publishing its encoding report failed.</summary>
    public string? PublishedPath { get; private set; }
    public Task<TestSignalRecordedClip> Completion { get; }
    public long VideoFrames => Interlocked.Read(ref videoFrames);
    public long AudioSampleFrames => Interlocked.Read(ref audioSampleFrames);
    internal event Action<NativeContainerAttempt>? ContainerAttempted;

    internal TestSignalRecording(Destination file, TestSignalScenario scenario, TimeSpan startElapsed, bool noInput, int capacity)
    {
        this.scenario = scenario;
        this.startElapsed = startElapsed;
        channels = ChannelCount(scenario);
        Path = file.Path;
        timeline.ObserveSignal(TimeSpan.Zero, noInput);
        queue = Channel.CreateBounded<Packet>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        diagnostics = file.Encoder?.CaptureDiagnostics;
        // The generator has its own thread. Its consumer must also wake independently of
        // thread-pool availability after every empty queue, including during background QC.
        Completion = Task.Factory.StartNew(() =>
        {
            try
            {
                return file.Encoder is { } encoder
                    ? WriteEncoded(file, encoder)
                    : WriteMovie(file.Staging, file.Stream!);
            }
            finally
            {
                queue.Writer.TryComplete();
                while (queue.Reader.TryRead(out var unwritten))
                    ArrayPool<byte>.Shared.Return(unwritten.Bytes);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public static RecordingCapacity EstimateCapacity(ulong available, RecordingEncoding encoding, bool validBitrate, int channels)
    {
        const double fps = (double)TestSignalGenerator.TimeScale / TestSignalGenerator.FrameDuration;
        if (!encoding.IsSoftware)
            return RecordingCapacity.AtRate(available, TestSignalGenerator.RowBytes * TestSignalGenerator.Height * fps
                + channels * sizeof(short) * TestSignalGenerator.SampleRate);
        var rate = validBitrate ? RecordingEncodingRules.EstimateSoftwareBytesPerSecond(encoding.Output, encoding.VideoKbps,
            (uint)channels, 16, encoding.AudioCodec ?? RecordingAudioCodec.Pcm, TestSignalGenerator.Width,
            TestSignalGenerator.Height, fps, TestSignalGenerator.SampleRate) : null;
        return RecordingCapacity.ForSoftware(available, rate);
    }

    private static int ChannelCount(TestSignalScenario scenario) => scenario == TestSignalScenario.MultiChannel ? 8 : 2;

    internal static Destination Open(string path, Func<string, Stream>? openStaging = null)
    {
        path = ValidatePath(path, ".mov");
        var staging = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, $".capturerack-{Guid.NewGuid():N}.partial");
        var stream = openStaging?.Invoke(staging) ?? new FileStream(staging, FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        return new(path, staging, Stream: stream);
    }

    internal static Destination OpenEncoded(string path, TestSignalScenario scenario, Action? beforeEncoderWrite = null,
        RecordingEncoding? encoding = null)
    {
        path = ValidatePath(path, ".mkv");
        var channelCount = ChannelCount(scenario);
        var encoder = new LiveEncodedRecording(path, encoding ?? Ffv1Pcm, NativeVideoTrack.FromQuickTime(Format),
            new NativePcmTrack(TestSignalGenerator.SampleRate, channelCount, 16, channelCount * sizeof(short)),
            beforeEncoderWrite: beforeEncoderWrite, verifyEncoders: true);
        return new(path, encoder.PartialPath, Encoder: encoder);
    }

    private static string ValidatePath(string path, string extension)
    {
        path = System.IO.Path.GetFullPath(path);
        if (!string.Equals(System.IO.Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"This recording format requires a {extension} filename.", nameof(path));
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException($"The recording destination already exists: {path}");
        return path;
    }

    // Called serially by the receiver between Start and Complete. The generator reuses both spans.
    internal void Offer(TestSignalGenerator source)
    {
        if (closed || Completion.IsCompleted)
            return;

        var video = source.VideoBytes;
        if (!video.IsEmpty)
            diagnostics?.ObserveVideo(source.FrameIndex * TestSignalGenerator.FrameDuration, TestSignalGenerator.FrameDuration);
        var pcm = source.AudioSamples;
        var bytes = ArrayPool<byte>.Shared.Rent(video.Length + pcm.Length * sizeof(short));
        try
        {
            video.CopyTo(bytes);
            QuickTimeMovie.CopyPcm16(pcm, bytes.AsSpan(video.Length, pcm.Length * sizeof(short)));
            var packet = new Packet(bytes, video.Length, source.AudioSampleFrames, source.FrameIndex, source.AudioTimestamp,
                source.Elapsed - startElapsed, source.NoInput);
            lock (writerGate)
            {
                if (diagnostics?.TryEnqueue(queue.Writer, packet, packet.Size(channels), !video.IsEmpty) ?? queue.Writer.TryWrite(packet))
                {
                    bytes = null; // The disk worker owns this packet.
                    Monitor.Pulse(writerGate);
                    return;
                }
            }
            Complete($"The recording write queue filled at input frame {source.FrameIndex}. Recording stopped.");
        }
        finally
        {
            if (bytes is not null)
                ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    internal Task<TestSignalRecordedClip> Complete(string? error = null)
    {
        lock (writerGate)
        {
            if (closed) return Completion;
            closed = true;
            captureError = error;
            stopped = DateTimeOffset.UtcNow;
            queue.Writer.TryComplete();
            Monitor.Pulse(writerGate);
        }
        return Completion;
    }

    private void Drain(Action<Packet> write)
    {
        Func<Packet, int> size = packet => packet.Size(channels);
        bool TryTake(out Packet packet) => diagnostics == null
            ? queue.Reader.TryRead(out packet!)
            : diagnostics.TryDequeue(queue.Reader, size, out packet);

        while (true)
        {
            Packet packet;
            lock (writerGate)
            {
                while (!TryTake(out packet))
                {
                    if (closed) return;
                    Monitor.Wait(writerGate);
                }
            }
            // File I/O and encoding never hold the producer lock.
            try
            {
                write(packet);
                elapsed = packet.Elapsed;
                if (packet.VideoLength > 0)
                {
                    timeline.Observe(packet.VideoTime, packet.NoInput, elapsed);
                    if (packet.NoInput)
                        noInputFrames++;
                    Interlocked.Increment(ref videoFrames);
                }
                Interlocked.Add(ref audioSampleFrames, packet.AudioFrames);
                audioPackets++;
            }
            finally { ArrayPool<byte>.Shared.Return(packet.Bytes); }
        }
    }

    private TestSignalRecordedClip WriteMovie(string staging, Stream stream)
    {
        bool received = false;
        RecordingTiming timing;
        try
        {
            using (stream)
            {
                var movie = new QuickTimeMovie(stream, Format, 16, (uint)channels);
                Drain(packet =>
                {
                    received = true;
                    if (packet.VideoLength > 0)
                        movie.WriteVideo(packet.Video, packet.VideoTime, TestSignalGenerator.FrameDuration, packet.Signal);
                    movie.WriteAudio(packet.Audio(channels), packet.AudioTime, packet.AudioFrames, packet.Signal);
                });
                movie.Finish();
                if (stream is FileStream fileStream)
                    fileStream.Flush(flushToDisk: true);
                else
                    stream.Flush();
                timing = movie.Timing;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!received && !queue.Reader.TryPeek(out _))
            {
                try { File.Delete(staging); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"Could not finish the MOV: {ex.Message} Could not remove '{staging}': {cleanup.Message}", ex);
                }
                throw;
            }
            throw new IOException($"Could not finish the MOV: {ex.Message} Partial data: '{staging}'.", ex);
        }
        try { File.Move(staging, Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"The finalized MOV is at '{staging}'. Could not publish '{Path}': {ex.Message}", ex);
        }
        PublishedPath = Path;
        return new(Path, CaptureLog(timing));
    }

    private TestSignalRecordedClip WriteEncoded(Destination file, LiveEncodedRecording encoder)
    {
        bool discardEmpty = false;
        try
        {
            var clock = new EncodedPacketTimeline();
            var audioTiming = new AudioTimestampTracker();
            Drain(packet =>
            {
                if (packet.VideoLength > 0)
                {
                    var (start, end) = clock.ClipTime(true, packet.VideoTime, TestSignalGenerator.FrameDuration, TestSignalGenerator.TimeScale);
                    encoder.Write(true, start, end, packet.Video);
                }
                var (audioStart, audioEnd) = clock.ClipTime(false, packet.AudioTime, packet.AudioFrames, TestSignalGenerator.SampleRate);
                encoder.Write(false, audioStart, audioEnd, packet.Audio(channels));
                audioTiming.Observe(packet.AudioTime, packet.AudioFrames, packet.Signal);
            });
            if (audioPackets == 0 && captureError is null)
            {
                discardEmpty = true;
                throw new InvalidOperationException("No recording was saved because the capture did not deliver video or PCM.");
            }
            if (captureError is { } error)
            {
                encoder.RecordInterruption(error);
                encoder.Finish(publish: false);
                throw new IOException($"{error} Recording prefix: {encoder.PartialPath}.");
            }
            if (VideoFrames == 0)
                throw new IOException($"No video was received for the encoded recording. Recording prefix: {encoder.PartialPath}.");
            encoder.Finish(progress: ContainerAttempted);
            var timing = new RecordingTiming(timeline.MissingFrames, 0, 0, audioTiming.Discontinuities, audioTiming.Resets,
                audioTiming.ApparentGapSamples, audioTiming.ApparentOverlapSamples, audioTiming.MaximumOffsetSamples, null, audioTiming.FirstIssue);
            return new(encoder.PublishedPath!, CaptureLog(timing, encoder.Deinterlaced));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            encoder.RecordInterruption(error.Message);
            throw;
        }
        finally
        {
            PublishedPath = encoder.PublishedPath;
            if (discardEmpty)
                file.DiscardUnstarted();
            else
                encoder.Dispose();
        }
    }

    private QcCaptureLog CaptureLog(RecordingTiming timing, bool deinterlaced = false)
    {
        var expected = new QcExpectedMedia(VideoFrames, AudioSampleFrames, deinterlaced ? "progressive" : "bt", 16, "v210",
            TestSignalGenerator.Width, TestSignalGenerator.Height, channels);
        // TestSignalGenerator's tones are always below digital full scale on every channel.
        return new QcCaptureLog("CaptureRack test signal", "Built-in", scenario.ToString(),
            channels > 2 ? $"{channels}-channel test tone" : "Stereo test tone", "525i59.94 NTSC", started, stopped,
            expected, VideoFrames - noInputFrames, noInputFrames, timing.SuspectedMissingVideoFrames,
            timing.AudioTimestampResets, audioPackets, 0, 0,
            [.. timeline.Events().Select(item => new QcEvent(item.Elapsed, item.Description))])
        {
            ChannelClips = new long[channels],
            CaptureError = captureError,
            Timing = timing,
            VideoSignalLossCount = timeline.SignalLossCount,
            VideoSignalLossDuration = timeline.SignalLossDuration(elapsed),
            VideoSignalLosses = timeline.SignalLosses(elapsed)
        };
    }

    internal sealed record Destination(string Path, string Staging, Stream? Stream = null, LiveEncodedRecording? Encoder = null)
    {
        // Called only if a concurrent start or stop wins before this destination receives a single packet.
        internal void DiscardUnstarted()
        {
            Stream?.Dispose();
            if (Encoder is { } encoder)
            {
                encoder.AbortEncoder();
                encoder.Dispose();
            }
            File.Delete(Staging);
        }
    }

    private sealed record Packet(byte[] Bytes, int VideoLength, int AudioFrames, long Index, long AudioTime,
        TimeSpan Elapsed, bool NoInput)
    {
        public long VideoTime => Index * TestSignalGenerator.FrameDuration;
        public VideoSignal Signal => NoInput ? VideoSignal.NoInput : VideoSignal.Present;
        public ReadOnlySpan<byte> Video => Bytes.AsSpan(0, VideoLength);
        public int Size(int channels) => VideoLength + AudioFrames * channels * sizeof(short);
        public ReadOnlySpan<byte> Audio(int channels) => Bytes.AsSpan(VideoLength, AudioFrames * channels * sizeof(short));
    }
}
