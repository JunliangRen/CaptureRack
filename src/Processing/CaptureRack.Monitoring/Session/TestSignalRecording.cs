using System.Buffers;
using System.Threading.Channels;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.TestSignals;
using CaptureRack.QualityControl;
using CaptureRack.Recording.QuickTime;

namespace CaptureRack.Monitoring.Session;

public sealed record TestSignalRecordedClip(string Path, QcCaptureLog Capture)
{
    public Task<QcResult> RunQcAsync(CancellationToken cancellation = default, Action<QcStage>? stageChanged = null) =>
        Task.Run(() => QcReports.RunAsync(Path, Capture, cancellation: cancellation, stageChanged: stageChanged), CancellationToken.None);
}

/// <summary>One segment of a running receiver. Completion includes draining, finalization and publication of the MOV.</summary>
public sealed class TestSignalRecording
{
    private static readonly QuickTimeVideoFormat Format = new(TestSignalGenerator.Width, TestSignalGenerator.Height,
        TestSignalGenerator.FrameDuration, TestSignalGenerator.TimeScale, TestSignalGenerator.FieldDominance,
        (uint)CapturePixelFormat.V210, TestSignalGenerator.RowBytes * TestSignalGenerator.Height);

    private readonly Channel<Packet> queue;
    private readonly TestSignalScenario scenario;
    private readonly int channels;
    private readonly DateTimeOffset started = DateTimeOffset.UtcNow;
    private readonly TimeSpan startElapsed;
    private readonly FrameTimeline timeline = new(TestSignalGenerator.FrameDuration, TestSignalGenerator.TimeScale, keepSignalHistory: true);
    private DateTimeOffset stopped;
    private string? captureError;
    private long videoFrames;
    private long audioSampleFrames;
    private bool closed;

    public string Path { get; }
    public Task<TestSignalRecordedClip> Completion { get; }
    public long VideoFrames => Interlocked.Read(ref videoFrames);
    public long AudioSampleFrames => Interlocked.Read(ref audioSampleFrames);

    internal TestSignalRecording((string Path, string Staging, Stream Stream) file, TestSignalScenario scenario,
        TimeSpan startElapsed, bool noInput, int capacity)
    {
        this.scenario = scenario;
        this.startElapsed = startElapsed;
        channels = scenario == TestSignalScenario.MultiChannel ? 8 : 2;
        Path = file.Path;
        timeline.ObserveSignal(TimeSpan.Zero, noInput);
        queue = Channel.CreateBounded<Packet>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        Completion = Task.Run(() => WriteMovieAsync(file.Staging, file.Stream));
    }

    internal static (string Path, string Staging, Stream Stream) Open(string path, Func<string, Stream>? openStaging = null)
    {
        path = System.IO.Path.GetFullPath(path);
        if (!string.Equals(System.IO.Path.GetExtension(path), ".mov", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Test signal recordings require a .mov filename.", nameof(path));
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException($"The recording destination already exists: {path}");
        var staging = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, $".capturerack-{Guid.NewGuid():N}.partial");
        var stream = openStaging?.Invoke(staging) ?? new FileStream(staging, FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        return (path, staging, stream);
    }

    // Called serially by the receiver between Start and Complete. The generator reuses both spans.
    internal void Offer(TestSignalGenerator source)
    {
        if (closed || Completion.IsCompleted)
            return;

        var video = source.VideoBytes;
        var pcm = source.AudioSamples;
        var bytes = ArrayPool<byte>.Shared.Rent(video.Length + pcm.Length * sizeof(short));
        try
        {
            video.CopyTo(bytes);
            QuickTimeMovie.CopyPcm16(pcm, bytes.AsSpan(video.Length, pcm.Length * sizeof(short)));
            var packet = new Packet(bytes, video.Length, source.AudioSampleFrames, source.FrameIndex, source.AudioTimestamp,
                source.Elapsed - startElapsed, source.NoInput);
            if (queue.Writer.TryWrite(packet))
            {
                bytes = null; // The disk worker owns this packet.
                return;
            }
            Complete($"The MOV write queue filled at input frame {source.FrameIndex}. Recording stopped.");
        }
        finally
        {
            if (bytes is not null)
                ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    internal Task<TestSignalRecordedClip> Complete(string? error = null)
    {
        if (!closed)
        {
            closed = true;
            captureError = error;
            stopped = DateTimeOffset.UtcNow;
            queue.Writer.TryComplete();
        }
        return Completion;
    }

    private async Task<TestSignalRecordedClip> WriteMovieAsync(string staging, Stream stream)
    {
        bool received = false;
        QcCaptureLog capture;
        try
        {
            using (stream)
            {
                var movie = new QuickTimeMovie(stream, Format, 16, (uint)channels);
                long noInputFrames = 0, audioPackets = 0;
                TimeSpan elapsed = TimeSpan.Zero;
                await foreach (var packet in queue.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    try
                    {
                        received = true;
                        elapsed = packet.Elapsed;
                        var signal = packet.NoInput ? VideoSignal.NoInput : VideoSignal.Present;
                        if (packet.VideoLength > 0)
                        {
                            long time = packet.Index * TestSignalGenerator.FrameDuration;
                            movie.WriteVideo(packet.Bytes.AsSpan(0, packet.VideoLength), time, TestSignalGenerator.FrameDuration, signal);
                            timeline.Observe(time, packet.NoInput, elapsed);
                            if (packet.NoInput)
                                noInputFrames++;
                        }
                        var audio = packet.Bytes.AsSpan(packet.VideoLength, packet.AudioFrames * channels * sizeof(short));
                        movie.WriteAudio(audio, packet.AudioTime, packet.AudioFrames, signal);
                        audioPackets++;
                        Interlocked.Exchange(ref videoFrames, movie.VideoFrames);
                        Interlocked.Exchange(ref audioSampleFrames, movie.AudioSamples);
                    }
                    finally { ArrayPool<byte>.Shared.Return(packet.Bytes); }
                }
                movie.Finish();
                if (stream is FileStream fileStream)
                    fileStream.Flush(flushToDisk: true);
                else
                    stream.Flush();
                var expected = new QcExpectedMedia(movie.VideoFrames, movie.AudioSamples, "bt", 16, "v210",
                    TestSignalGenerator.Width, TestSignalGenerator.Height, channels);
                // TestSignalGenerator's tones are always below digital full scale on every channel.
                capture = new QcCaptureLog("CaptureRack test signal", "Built-in", scenario.ToString(),
                    channels > 2 ? $"{channels}-channel test tone" : "Stereo test tone", "525i59.94 NTSC", started, stopped,
                    expected, movie.VideoFrames - noInputFrames, noInputFrames, movie.Timing.SuspectedMissingVideoFrames,
                    movie.Timing.AudioTimestampResets, audioPackets, 0, 0,
                    timeline.Events().Select(item => new QcEvent(item.Elapsed, item.Description)).ToArray())
                {
                    ChannelClips = new long[channels],
                    CaptureError = captureError,
                    Timing = movie.Timing,
                    VideoSignalLossCount = timeline.SignalLossCount,
                    VideoSignalLossDuration = timeline.SignalLossDuration(elapsed),
                    VideoSignalLosses = timeline.SignalLosses(elapsed)
                };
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
        finally
        {
            queue.Writer.TryComplete();
            while (queue.Reader.TryRead(out var unwritten))
                ArrayPool<byte>.Shared.Return(unwritten.Bytes);
        }
        try { File.Move(staging, Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"The finalized MOV is at '{staging}'. Could not publish '{Path}': {ex.Message}", ex);
        }
        return new TestSignalRecordedClip(Path, capture);
    }

    private sealed record Packet(byte[] Bytes, int VideoLength, int AudioFrames, long Index, long AudioTime,
        TimeSpan Elapsed, bool NoInput);
}
