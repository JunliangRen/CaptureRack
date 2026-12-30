using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Threading.Channels;
using CaptureRack.Core;
using CaptureRack.Camera;
using CaptureRack.QualityControl;
using CaptureRack.Recording.Matroska;

namespace CaptureRack.Recording;

public sealed class CameraPacketRecording
{
    private const int QueueBudget = 128 * 1024 * 1024;
    private readonly object gate = new();
    private readonly Channel<Packet> queue = Channel.CreateUnbounded<Packet>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly NativeVideoTrack video;
    private readonly NativePcmTrack? audio;
    private readonly long started = Stopwatch.GetTimestamp();
    private int queuedBytes;
    private readonly DateTimeOffset beganUtc = DateTimeOffset.UtcNow;
    private DateTimeOffset? endedUtc;
    private readonly string? device;
    private readonly NativeCaptureFormat videoFormat;
    private readonly NativeCaptureFormat? audioFormat;
    private readonly StreamEvidence videoEvidence = new();
    private readonly StreamEvidence audioEvidence = new();
    private readonly Action<NativeContainerAttempt>? reportProgress;
    private readonly List<NativeContainerAttempt> attempts = [];
    private long rejectedPackets;
    public long RejectedPackets => Interlocked.Read(ref rejectedPackets);
    private bool completed;
    private bool startedVideo;
    private readonly bool compressed;
    private readonly string source;
    private readonly bool software;
    private readonly LiveEncodingDiagnostics? encodingDiagnostics;
    private readonly VideoSequenceCounter videoSequence;
    private readonly (string? FfmpegPath, string? FfprobePath) tools;

    private CameraPacketRecording(string path, FileStream? file, LiveEncodedRecording? live, NativeVideoTrack video, NativePcmTrack? audio,
        NativeCaptureFormat inputVideo, NativeCaptureFormat? inputAudio, bool compressed, string source, (string?, string?) tools,
        string? device, Action<NativeContainerAttempt>? reportProgress)
    {
        Path = path;
        PartialPath = path + (live is null ? ".partial" : ".partial.mkv");
        software = live is not null;
        encodingDiagnostics = live?.CaptureDiagnostics;
        videoSequence = encodingDiagnostics?.VideoSequence ?? new();
        this.video = video;
        this.audio = audio;
        this.compressed = compressed;
        this.source = source;
        videoFormat = inputVideo;
        audioFormat = inputAudio;
        this.device = device;
        this.reportProgress = reportProgress;
        this.tools = tools;
        Completion = Task.Run(() => WriteAsync(file, live));
        if (live is not null)
            _ = WatchEncoderAsync(live);
    }

    public string Path { get; }
    public string PartialPath { get; }
    public Task<string> Completion { get; }
    public string? ReportError { get; private set; }

    private async Task WatchEncoderAsync(LiveEncodedRecording live)
    {
        try { await live.OutputEnded.ConfigureAwait(false); }
        catch (Exception) { /* CheckHealth reports the completed output failure below. */ }
        lock (gate)
        {
            if (completed)
                return;
            try { live.CheckHealth(); }
            catch (IOException error) { Complete(error); }
        }
    }

    public static CameraPacketRecording StartPackedVideo(string path, string source, string device,
        string encodingTag, int width, int height, long frameTicks, uint? fieldOrder, RecordingEncoding encoding,
        (string? FfmpegPath, string? FfprobePath) tools) =>
        StartPackedVideo(path, source, device, encodingTag, width, height, frameTicks, fieldOrder, encoding, tools, null);

    public static CameraPacketRecording StartPackedVideo(string path, string source, string device,
        string encodingTag, int width, int height, long frameTicks, uint? fieldOrder, RecordingEncoding encoding,
        (string? FfmpegPath, string? FfprobePath) tools, CaptureAudioInfo? pcm) =>
        StartPackedVideo(path, source, device, encodingTag, width, height, frameTicks, fieldOrder, encoding, tools, pcm, null);

    public static CameraPacketRecording StartPackedVideo(string path, string source, string device,
        string encodingTag, int width, int height, long frameTicks, uint? fieldOrder, RecordingEncoding encoding,
        (string? FfmpegPath, string? FfprobePath) tools, CaptureAudioInfo? pcm, CameraInput? inputConnector) =>
        StartPackedVideo(path, source, device, encodingTag, width, height, frameTicks, fieldOrder, encoding, tools, pcm, inputConnector, null);

    public static CameraPacketRecording StartPackedVideo(string path, string source, string device,
        string encodingTag, int width, int height, long frameTicks, uint? fieldOrder, RecordingEncoding encoding,
        (string? FfmpegPath, string? FfprobePath) tools, CaptureAudioInfo? pcm, CameraInput? inputConnector,
        Action<NativeContainerAttempt>? reportProgress)
    {
        NativePcmTrack? audioTrack = null;
        NativeCaptureFormat? audioFormat = null;
        if (pcm != null)
        {
            if (pcm.Codec != "PCM" || pcm.Channels is not > 0 || pcm.SampleRateHz is not > 0 ||
                pcm.BitDepth is not (16 or 24 or 32))
                throw new NotSupportedException("Expected interleaved signed little-endian PCM with a negotiated channel count and sample rate.");
            int align = checked(pcm.Channels.Value * (pcm.BitDepth.Value / 8));
            audioTrack = new(pcm.SampleRateHz.Value, pcm.Channels.Value, pcm.BitDepth.Value, align);
            audioFormat = new("Audio", pcm.Codec, Guid.Empty, null, null, null, null, pcm.SampleRateHz, pcm.Channels, pcm.BitDepth);
        }
        bool mpeg2 = encodingTag == "MPEG2";
        bool compressed = mpeg2 || encodingTag == "MJPG";
        var yuv = CameraYuv420.FromEncoding(encodingTag);
        var rgb = PackedRgbLayout.FromEncoding(encodingTag);
        var packedRow = CameraPacked422.RowBytes(encodingTag, (uint)width);
        if (!(compressed || yuv.HasValue || rgb.HasValue || packedRow.HasValue) || width <= 0 || height <= 0 || frameTicks <= 0 ||
            yuv.HasValue && ((width | height) & 1) != 0)
            throw new NotSupportedException("Unsupported camera recording format.");
        var bitmap = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(bitmap, bitmap.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(4), width);
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(8), height);
        BinaryPrimitives.WriteUInt16LittleEndian(bitmap.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bitmap.AsSpan(14), (ushort)(compressed ? 24 : yuv.HasValue ? 12 : encodingTag == "v210" ? 20 : (rgb?.BytesPerPixel * 8 ?? 16)));
        var pixelTag = rgb.HasValue ? System.Text.Encoding.ASCII.GetBytes(rgb.Value.MatroskaTag) : null;
        if (pixelTag is null)
            System.Text.Encoding.ASCII.GetBytes(mpeg2 ? "MPG2" : yuv?.FourCc ?? encodingTag, bitmap.AsSpan(16, 4));
        if (!compressed)
        {
            int frameBytes = checked(yuv.HasValue ? width * (height + height / 2) : rgb is { } layout ? width * layout.BytesPerPixel * height : (int)packedRow!.Value * height);
            BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(20), frameBytes);
        }
        var track = new NativeVideoTrack(bitmap, width, height, frameTicks, fieldOrder, pixelTag, mpeg2)
        {
            FullRange = yuv?.FullRange
        };
        var format = new NativeCaptureFormat("Video", encodingTag, Guid.Empty, width, height, frameTicks,
            fieldOrder switch { 0 => "progressive", 1 => "top-first", 6 => "bottom-first", _ => null }, null, null, null)
        { InputConnector = inputConnector };
        return Start(path, track, audioTrack, format, audioFormat, compressed, source, tools, device, reportProgress, encoding);
    }

    internal static CameraPacketRecording Start(string path, NativeVideoTrack videoTrack, NativePcmTrack? audioTrack,
        NativeCaptureFormat video, NativeCaptureFormat? audio, bool compressed, string source,
        (string? FfmpegPath, string? FfprobePath) tools, string? device,
        Action<NativeContainerAttempt>? reportProgress, RecordingEncoding? encoding)
    {
        if (encoding?.IsSoftware == true)
            return new CameraPacketRecording(path, null, new LiveEncodedRecording(path, encoding, videoTrack, audioTrack, tools.FfmpegPath, ffprobe: tools.FfprobePath, inputConnector: video.InputConnector),
                videoTrack, audioTrack, video, audio, compressed, source, tools, device, reportProgress);
        var file = new FileStream(path + ".partial", FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, 256 * 1024);
        return new CameraPacketRecording(path, file, null, videoTrack, audioTrack, video, audio, compressed, source, tools, device, reportProgress);
    }

    private long driverDropped = -1;

    public void ReportDriverDrops(long clipCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(clipCount);
        lock (gate)
        {
            if (completed) return;
            Interlocked.Exchange(ref driverDropped, clipCount);
            encodingDiagnostics?.ReportDriverDrops(clipCount);
        }
    }

    public void Accept(bool isVideo, CaptureSample sample)
    {
        var length = sample.Bytes.Length;
        if (length == 0 || !isVideo && audio is null)
            return;

        lock (gate)
        {
            if (completed)
                return;
            (isVideo ? videoEvidence : audioEvidence).Observe(sample);
            if (isVideo)
            {
                videoSequence.Observe(sample.FrameSequence);
                encodingDiagnostics?.ObserveVideo(sample.StartTime?.Ticks, video.Mpeg2 ? 0 : video.FrameTicks, sample.Discontinuity);
            }
            if (video.Mpeg2 && !startedVideo)
            {
                if (!isVideo || sample.Bytes.IndexOf(Mpeg2SequenceHeader) < 0)
                    return;
                startedVideo = true;
            }
            if (length > QueueBudget - Volatile.Read(ref queuedBytes))
            {
                Interlocked.Increment(ref rejectedPackets);
                encodingDiagnostics?.Reject(isVideo);
                Complete(new IOException(software
                    ? "The software recording queue filled. The encoder or storage did not keep up with capture."
                    : $"The {source} recording queue filled before samples could be written."));
                return;
            }
            if (!isVideo && length % audio!.BlockAlign != 0)
            {
                Interlocked.Increment(ref rejectedPackets);
                Complete(new IOException($"The {source} source delivered an incomplete PCM sample."));
                return;
            }
            var bytes = ArrayPool<byte>.Shared.Rent(length);
            sample.Bytes.CopyTo(bytes);
            Interlocked.Add(ref queuedBytes, length);
            var packet = new Packet(isVideo, bytes, length, sample.StartTime?.Ticks,
                sample.EndTime?.Ticks, Stopwatch.GetElapsedTime(started).Ticks);
            var added = encodingDiagnostics is null
                ? queue.Writer.TryWrite(packet)
                : encodingDiagnostics.TryEnqueue(queue.Writer, packet, length, isVideo);
            if (!added)
                Release(packet);
        }
    }

    public void RejectIncompleteVideo(uint? frameSequence)
    {
        lock (gate)
        {
            if (completed) return;
            videoSequence.Observe(frameSequence);
            Complete(new InvalidDataException("Incomplete camera frame during recording."));
        }
    }

    public void Complete(Exception? error = null)
    {
        lock (gate)
        {
            completed = true;
            endedUtc ??= DateTimeOffset.UtcNow;
            queue.Writer.TryComplete(error);
        }
    }

    private static ReadOnlySpan<byte> Mpeg2SequenceHeader => [0, 0, 1, 0xb3];

    private static bool IsMpeg2Keyframe(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> pictureStart = [0, 0, 1, 0];
        var offset = bytes.IndexOf(pictureStart);
        return offset >= 0 && bytes.Length - offset >= 6 && (bytes[offset + 5] >> 3 & 7) == 1;
    }

    private async Task<string> WriteAsync(FileStream? file, LiveEncodedRecording? live)
    {
        using var encoder = live;
        string? savedPath = null;
        string? failure = null;
        try
        {
            using (file)
            {
                var writer = file is null ? null : new NativeMatroskaWriter(file, video, audio);
                var videoClock = new TrackClock();
                var audioClock = new TrackClock();
                long? nativeOrigin = null;
                try
                {
                    var packets = encodingDiagnostics is null
                        ? queue.Reader.ReadAllAsync()
                        : encodingDiagnostics.ReadAllAsync(queue.Reader, static packet => packet.Length);
                    await foreach (var packet in packets.ConfigureAwait(false))
                    {
                        try
                        {
                            if (packet.Start is { } start)
                                nativeOrigin ??= start - packet.Arrival;
                            var clock = packet.IsVideo ? videoClock : audioClock;
                            var nominal = packet.IsVideo ? video.FrameTicks :
                                packet.Length / audio!.BlockAlign * TimeSpan.TicksPerSecond / audio.SampleRate;
                            var mpeg2 = packet.IsVideo && video.Mpeg2;
                            var (time, end) = clock.Advance(packet, nativeOrigin, nominal, mpeg2);
                            var bytes = packet.Buffer.AsSpan(0, packet.Length);
                            var keyframe = !mpeg2 || IsMpeg2Keyframe(bytes);
                            if (live is not null)
                                live.Write(packet.IsVideo, time, end, bytes, keyframe);
                            else
                                writer!.Write(packet.IsVideo, time, end, bytes, keyframe);
                            (packet.IsVideo ? videoEvidence : audioEvidence).Written(packet.Length);
                        }
                        finally { Release(packet); }
                    }
                }
                finally
                {
                    writer?.Finish();
                    file?.Flush(flushToDisk: true);
                }
                if (!videoClock.Seen)
                    throw new IOException($"The {source} recording received no video frames.");
                if (audio is not null && !audioClock.Seen)
                    throw new IOException($"The selected {source} audio stream delivered no samples.");
                if (live is not null)
                {
                    try { live.Finish(progress: reportProgress); }
                    catch (IOException error) when (live.PublishedPath != null)
                    {
                        // The container is already committed. Keep its path for QC, but never
                        // treat an existing report at the rejected destination as ours.
                        ReportError = error.Message;
                    }
                    savedPath = live.PublishedPath!;
                    return savedPath;
                }
            }
            savedPath = await NativeRecordingContainer.FinalizeAsync(PartialPath, Path, compressed, tools, attempt =>
            {
                attempts.Add(attempt);
                reportProgress?.Invoke(attempt);
            }, mpeg2: video.Mpeg2).ConfigureAwait(false);
            return savedPath;
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            live?.RecordInterruption(failure);
            throw;
        }
        finally
        {
            Complete();
            while (TryDequeue(out var packet))
                Release(packet);
            var reportMedia = savedPath ?? PartialPath;
            try
            {
                var media = new FileInfo(reportMedia);
                if (media.Exists && live is null)
                    await new NativeCaptureReport(media.Name, media.Length, device, beganUtc, endedUtc!.Value,
                        videoFormat, audioFormat, videoEvidence.Snapshot(), audio is null ? null : audioEvidence.Snapshot(),
                        video.Mpeg2 ? null : videoEvidence.WrittenPackets,
                        audio is null ? 0 : audioEvidence.WrittenBytes / audio.BlockAlign,
                        attempts, failure)
                    {
                        CaptureBackend = NativeCaptureReport.KnownBackend(source),
                        WriterRejectedPackets = RejectedPackets,
                        DriverDroppedVideoFrames = driverDropped >= 0 ? driverDropped : null,
                        InputVideoSequence = videoSequence.Snapshot()
                    }.SaveAsync(reportMedia).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ReportError = ex.Message;
            }
        }
    }

    private bool TryDequeue(out Packet packet) => encodingDiagnostics is null
        ? queue.Reader.TryRead(out packet)
        : encodingDiagnostics.TryDequeue(queue.Reader, static packet => packet.Length, out packet);

    private void Release(Packet packet)
    {
        ArrayPool<byte>.Shared.Return(packet.Buffer);
        Interlocked.Add(ref queuedBytes, -packet.Length);
    }

    private readonly record struct Packet(bool IsVideo, byte[] Buffer, int Length, long? Start, long? End, long Arrival);

    private sealed class StreamEvidence
    {
        private long received, missing, repeated, regressing, discontinuities;
        private long? lastStart;
        internal long WrittenPackets { get; private set; }
        internal long WrittenBytes { get; private set; }

        internal void Observe(CaptureSample sample)
        {
            if (sample.Discontinuity && received != 0)
                discontinuities++;
            received++;
            if (sample.StartTime is not { } start)
            {
                missing++;
                return;
            }
            if (start.Ticks == lastStart)
                repeated++;
            else if (start.Ticks < lastStart)
                regressing++;
            lastStart = start.Ticks;
        }

        internal void Written(int bytes)
        {
            WrittenPackets++;
            WrittenBytes += bytes;
        }

        internal NativeCaptureCounts Snapshot() =>
            new(received, WrittenPackets, WrittenBytes, missing, repeated, regressing, discontinuities);
    }

    private sealed class TrackClock
    {
        private long previousStart, next;
        internal bool Seen { get; private set; }

        internal (long Start, long End) Advance(Packet packet, long? nativeOrigin, long nominal, bool reordered)
        {
            var timestamp = packet.Start - nativeOrigin;
            var start = timestamp >= 0 && (reordered || !Seen || timestamp > previousStart)
                ? timestamp.Value
                : Seen ? next : packet.Arrival;
            var duration = packet.End - packet.Start;
            var end = start + (duration > 0 ? duration.Value : nominal);
            next = Math.Max(next, end);
            previousStart = start;
            Seen = true;
            return (start, end);
        }
    }
}
