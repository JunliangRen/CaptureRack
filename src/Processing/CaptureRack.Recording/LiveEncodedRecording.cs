using System.Diagnostics;
using System.Text.Json;
using CaptureRack.QualityControl;
using CaptureRack.Recording.Matroska;

namespace CaptureRack.Recording;

internal sealed class LiveEncodedRecording : IDisposable
{
    private readonly Process encoder;
    private readonly NativeMatroskaWriter input;
    private readonly Task<string> diagnostics;
    private readonly Task<long> writing;
    private readonly string path;
    private readonly string partial;
    private readonly string checkpoint;
    private readonly RecordingEncoding options;
    private readonly DateTimeOffset started = DateTimeOffset.UtcNow;
    private readonly NativeVideoTrack video;
    private readonly NativePcmTrack? audio;
    private readonly CaptureRack.Camera.CameraInput? inputConnector;
    private readonly LiveMatroskaRecovery recovery = new();
    private readonly Timer watchdog;
    private long writeStarted;
    private bool finished;
    private bool discarded;
    private bool checkpointCreated;
    private bool interruptedCheckpointPending;
    private string? interruption;
    private long videoPackets, audioPackets, durablePosition;
    private long longestEncoderWrite, longestDiskWrite, longestDiskFlush;
    private readonly Action? beforeEncoderWrite;
    private readonly Func<Task>? beforeDiskWrite;
    internal LiveEncodingDiagnostics CaptureDiagnostics { get; } = new();
    internal bool Deinterlaced => options.AppliesDeinterlacing(video.FieldOrder);
    private readonly (string? FfmpegPath, string? FfprobePath) tools;
    private readonly List<NativeContainerAttempt> containerAttempts = [];
    internal string? PublishedPath { get; private set; }
    internal string PartialPath => partial;
    // Read on the writer after shutdown. A completed remux may have chosen a different
    // extension even when publishing its encoding report subsequently failed.
    internal string? RetainedPath => PublishedPath ?? (!discarded && File.Exists(partial) ? partial : null);
    internal Task OutputEnded => writing;

    internal void RecordInterruption(string reason) =>
        Interlocked.CompareExchange(ref interruption, reason, null);

    internal void CheckHealth()
    {
        if (writing.IsFaulted)
        {
            var error = writing.Exception?.InnerException;
            throw new IOException($"Could not write the encoded output. {error?.Message} Recording prefix: {partial}.", error);
        }
        if (writing.IsCompleted)
        {
            var detail = diagnostics.IsCompletedSuccessfully ? diagnostics.Result.Trim() : "";
            throw new IOException($"The live encoder exited before capture stopped. Recording prefix: {partial}. {detail}".TrimEnd());
        }
    }

    internal LiveEncodedRecording(string outputPath, RecordingEncoding options, NativeVideoTrack video, NativePcmTrack? audio,
        string? ffmpeg = null, Action? beforeEncoderWrite = null, Func<Task>? beforeDiskWrite = null, string? ffprobe = null, bool verifyEncoders = false,
        CaptureRack.Camera.CameraInput? inputConnector = null)
    {
        path = outputPath;
        partial = outputPath + ".partial.mkv";
        checkpoint = partial + ".checkpoint.json";
        this.options = options;
        this.video = video;
        this.audio = audio;
        this.inputConnector = inputConnector;
        this.beforeEncoderWrite = beforeEncoderWrite;
        this.beforeDiskWrite = beforeDiskWrite;
        if (Path.Exists(path) || Path.Exists(checkpoint) || Path.Exists(path + ".encoding.json"))
            throw new IOException($"The recording destination already exists: {path}.");
        var (installedEncoder, installedProbe) = QcReports.FindTools();
        tools = (ffmpeg ?? installedEncoder, ffprobe ?? installedProbe);
        var executable = tools.FfmpegPath ??
            throw new InvalidOperationException("Software encoding requires FFmpeg.");
        var codecArgs = options.Arguments(video.FieldOrder, audio?.Bits, audio?.Channels, audio?.SampleRate ?? 48000, video.Height);
        if (verifyEncoders)
        {
            if (tools.FfprobePath is null)
                throw new InvalidOperationException("Software recording requires FFprobe to verify the saved file.");
            var available = NativeRecordingContainer.ReadEncoderListAsync(executable).GetAwaiter().GetResult();
            VerifyEncoders(codecArgs, available);
        }
        // Preserve full-range samples during the conversion to an FFV1-supported pixel layout.
        bool jpeg = video.BitmapHeader.Length >= 20 && video.BitmapHeader.AsSpan(16, 4).SequenceEqual("MJPG"u8);
        if (options.Output == RecordingOutput.Ffv1 && (video.FullRange == true || jpeg))
            codecArgs = [.. codecArgs, "-vf", "scale=in_range=full:out_range=full", "-color_range", "pc"];
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        string[] arguments = ["-hide_banner", "-nostdin", "-loglevel", "error", "-xerror",
            "-probesize", "1048576", "-analyzeduration", "500000", "-f", "matroska", "-i", "pipe:0",
            "-map", "0:v:0", "-map", "0:a?", "-fps_mode", "passthrough", ..codecArgs,
            "-f", "matroska", "-live", "1", "-cluster_time_limit", "500", "-write_crc32", "1", "-flush_packets", "1", "pipe:1"];
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1, FileOptions.SequentialScan);
        Process? process = null;
        Task<long>? outputTask = null;
        try
        {
            process = Process.Start(start) ?? throw new IOException("FFmpeg could not start.");
            encoder = process;
            diagnostics = encoder.StandardError.ReadToEndAsync();
            writing = outputTask = PersistAsync(file);
            input = new NativeMatroskaWriter(encoder.StandardInput.BaseStream, video, audio, streaming: true);
            watchdog = new Timer(_ => AbortStalledEncoder(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
        catch
        {
            if (process is null)
                file.Dispose();
            else
            {
                using (process)
                {
                    AbortEncoder();
                    if (outputTask is null)
                        file.Dispose();
                    else
                    {
                        try { outputTask.GetAwaiter().GetResult(); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
                    }
                }
            }
            try
            {
                if (new FileInfo(partial) is { Exists: true, Length: 0 })
                    File.Delete(partial);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    internal static void VerifyEncoders(string[] arguments, string listing)
    {
        var names = listing.Split('\n').Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2 && parts[0].Length == 6 && parts[0][0] is 'V' or 'A')
            .Select(parts => parts[1]).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i + 1 < arguments.Length; i++)
        {
            if (arguments[i] is "-c:v" or "-c:a" && arguments[i + 1] != "copy" && !names.Contains(arguments[i + 1]))
                throw new NotSupportedException($"This FFmpeg installation does not provide the {arguments[i + 1]} encoder.");
        }
    }

    internal void Write(bool isVideo, long start, long end, ReadOnlySpan<byte> bytes, bool keyframe = true)
    {
        CheckHealth();
        if (encoder.HasExited)
            throw Failure();
        var startTimestamp = Stopwatch.GetTimestamp();
        Volatile.Write(ref writeStarted, startTimestamp);
        try
        {
            try
            {
                beforeEncoderWrite?.Invoke();
                input.Write(isVideo, start, end, bytes, keyframe);
            }
            finally
            {
                Volatile.Write(ref writeStarted, 0);
                RecordDuration(ref longestEncoderWrite, startTimestamp);
            }
            if (isVideo)
                Interlocked.Increment(ref videoPackets);
            else
                Interlocked.Increment(ref audioPackets);
        }
        catch (IOException error)
        {
            if (encoder.WaitForExit(100))
                throw Failure();
            throw new IOException($"The live encoder stopped accepting samples. Recording prefix: {partial}.", error);
        }
    }

    // Only the owner of a clean, never-fed recording may release its CreateNew reservation.
    // An encoder or disk failure must still leave the partial available for diagnosis.
    internal void DiscardUnstarted()
    {
        if (finished || videoPackets != 0 || audioPackets != 0)
            throw new InvalidOperationException("Cannot discard a started recording.");
        CheckHealth();
        if (encoder.HasExited)
            throw Failure();
        if (Volatile.Read(ref interruption) is { } reason)
            throw new IOException($"{reason} Recording prefix: {partial}.");
        finished = true;
        // Even an empty segment has a buffered Matroska header. Closing stdin after
        // killing FFmpeg can flush that header into a broken pipe on Windows.
        try { encoder.StandardInput.BaseStream.Close(); }
        finally { AbortEncoder(); }
        if (writing.GetAwaiter().GetResult() != 0 || new FileInfo(partial).Length != 0)
            throw new IOException($"Unexpected output from an empty recording. Recording prefix: {partial}.");
        File.Delete(partial);
        discarded = true;
    }

    internal IOException DrainFailure(string first, Exception failure)
    {
        var detail = failure.Message;
        if (failure.InnerException is { } inner && !detail.Contains(inner.Message, StringComparison.Ordinal))
            detail += " " + inner.Message;
        var message = detail.StartsWith(first, StringComparison.Ordinal) ? detail : $"{first} {detail}";
        if (!message.Contains(partial, StringComparison.Ordinal))
            message += $" Recording prefix: {partial}.";
        // Finish may already have written a checkpoint with the final error alone.
        // Refresh it after the output worker exits, using only durable bytes.
        Volatile.Write(ref interruption, message);
        interruptedCheckpointPending = true;
        return new IOException(message, failure);
    }

    internal IOException FinishInterrupted(string reason)
    {
        RecordInterruption(reason);
        Finish(publish: false);
        return new IOException($"{reason} Recording prefix: {PartialPath}.");
    }

    internal void Finish(bool publish = true, Action<NativeContainerAttempt>? progress = null)
    {
        if (finished)
            return;
        finished = true;
        var published = false;
        if (!publish)
            RecordInterruption("Recording was interrupted.");
        try
        {
            encoder.StandardInput.BaseStream.Close();
            if (!encoder.WaitForExit(30000))
            {
                encoder.Kill();
                throw new IOException($"The live encoder stalled while closing. Recording prefix: {partial}.");
            }
            var bytes = writing.GetAwaiter().GetResult();
            if (encoder.ExitCode != 0 || bytes == 0 || recovery.CompletePrefix == 0)
                throw Failure();
            if (!publish)
            {
                TrySaveInterruptedCheckpoint();
                return;
            }
            if (interruption is { } reason)
                throw new IOException(reason);
            if (!recovery.IsComplete(bytes))
                throw new IOException("The live encoder left an incomplete Matroska element.");
            using (var output = new FileStream(partial, FileMode.Append, FileAccess.Write, FileShare.Read))
            {
                recovery.AppendIndex(output);
                output.Flush(flushToDisk: true);
            }
            PublishedPath = NativeRecordingContainer.FinalizeAsync(partial, path, false, tools, attempt =>
            {
                containerAttempts.Add(attempt);
                progress?.Invoke(attempt);
            }, mpeg2: options.Output == RecordingOutput.Mpeg2).GetAwaiter().GetResult();
            published = true;
            WriteCheckpoint(durablePosition);
            RecordingFile.Publish(checkpoint, PublishedPath + ".encoding.json");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (published)
                throw new IOException($"Recording saved to '{PublishedPath}'. The encoding report remains at '{checkpoint}'. {error.Message}", error);
            RecordInterruption(error.Message);
            interruptedCheckpointPending = !writing.IsCompleted;
            if (!interruptedCheckpointPending)
                TrySaveInterruptedCheckpoint();
            if (error.Message.Contains(partial, StringComparison.Ordinal))
                throw;
            throw new IOException($"{error.Message} Recording prefix: {partial}.", error);
        }
    }

    private async Task<long> PersistAsync(FileStream file)
    {
        using (file)
        {
            var buffer = new byte[128 * 1024];
            var flushTick = Task.Delay(1000);
            long flushed = 0, writtenPosition = 0;
            try
            {
                var output = encoder.StandardOutput.BaseStream;
                while (true)
                {
                    var next = output.ReadAsync(buffer.AsMemory()).AsTask();
                    if (file.Position != flushed &&
                        await Task.WhenAny(next, flushTick).ConfigureAwait(false) != next)
                    {
                        Checkpoint(file);
                        flushed = file.Position;
                        flushTick = Task.Delay(1000);
                    }
                    var read = await next.ConfigureAwait(false);
                    if (read == 0)
                        break;
                    var startedWriting = Stopwatch.GetTimestamp();
                    try
                    {
                        if (beforeDiskWrite is not null)
                            await beforeDiskWrite().ConfigureAwait(false);
                        await file.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                        writtenPosition = file.Position;
                    }
                    finally { RecordDuration(ref longestDiskWrite, startedWriting); }
                    if (flushTick.IsCompleted)
                    {
                        Checkpoint(file);
                        flushed = file.Position;
                        flushTick = Task.Delay(1000);
                    }
                }
                Checkpoint(file);
                return file.Length;
            }
            catch (Exception error)
            {
                RecordInterruption(error.Message);
                AbortEncoder();
                if (writtenPosition > durablePosition)
                {
                    // A failing write may have left a partial buffer. Scan only acknowledged writes.
                    try { Checkpoint(file, writtenPosition); }
                    catch (Exception checkpointError) when (checkpointError is IOException or UnauthorizedAccessException or InvalidDataException) { }
                }
                throw;
            }
        }
    }

    private void Checkpoint(FileStream file) => Checkpoint(file, file.Position);

    private void Checkpoint(FileStream file, long writtenPosition)
    {
        var startedFlushing = Stopwatch.GetTimestamp();
        try { file.Flush(flushToDisk: true); }
        finally { RecordDuration(ref longestDiskFlush, startedFlushing); }
        var flushedPosition = Math.Min(writtenPosition, file.Length);
        if (flushedPosition == 0)
            return;
        durablePosition = flushedPosition;
        using (var media = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            recovery.Scan(media, durablePosition);
        WriteCheckpoint(durablePosition);
    }

    private void TrySaveInterruptedCheckpoint()
    {
        if (!writing.IsCompleted || durablePosition == 0)
            return;
        try { WriteCheckpoint(durablePosition); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private void WriteCheckpoint(long durableBytes)
    {
        var queue = CaptureDiagnostics.Queue;
        var videoSent = Interlocked.Read(ref videoPackets);
        var diskWrite = ReadMilliseconds(ref longestDiskWrite);
        var diskFlush = ReadMilliseconds(ref longestDiskFlush);
        var lossyKbps = audio is null ? null : RecordingEncodingRules.LossyAudioKbps(options.AudioCodec);
        var state = JsonSerializer.SerializeToUtf8Bytes(new
        {
            mode = "software_realtime",
            containerAttempts = containerAttempts.Select(a => new { a.Container, Status = a.Status.ToString(), a.Detail }),
            codec = options.Output.ToString(),
            options.VideoKbps,
            options.Level,
            deinterlaced = Deinterlaced,
            audioCodec = audio is null ? null : lossyKbps switch { 320 => "aac", 384 => "mp2", _ => options.UsesFlacAudio(audio.Channels) ? "flac" : "pcm" },
            audioTargetKbps = lossyKbps,
            audioTailPaddingSamples = lossyKbps == 384 ? RecordingEncoding.Mp2DelaySamples : 0,
            flacLevel = audio is not null && options.UsesFlacAudio(audio.Channels) ? 8 : (int?)null,
            outputAudioBits = audio is null || lossyKbps.HasValue ? (int?)null : options.UsesFlacAudio(audio.Channels) ? Math.Max(16, audio.Bits) : audio.Bits,
            queuePeakPackets = queue.PeakPackets,
            queuePeakBytes = queue.PeakBytes,
            queueRejectedPackets = queue.RejectedPackets,
            queueRejectedVideoPackets = queue.RejectedVideoPackets,
            captureVideoPackets = queue.CapturedVideoPackets,
            captureEstimatedMissingVideoFrames = queue.ComparableVideoIntervals > 0 ? queue.EstimatedMissingFrames : (long?)null,
            captureComparableVideoIntervals = queue.ComparableVideoIntervals,
            driverDroppedVideoFrames = CaptureDiagnostics.DriverDroppedVideoFrames,
            inputConnector,
            inputVideoSequence = CaptureDiagnostics.VideoSequence.Snapshot(),
            captureVideoDiscontinuities = queue.CaptureDiscontinuities,
            captureVideoTimestampsMissing = queue.TimestampsMissing,
            captureVideoTimestampsRepeated = queue.TimestampsRepeated,
            captureVideoTimestampsRegressed = queue.TimestampsRegressed,
            videoPacketsToEncoder = videoSent,
            videoFramesToEncoder = video.Mpeg2 ? (long?)null : videoSent,
            decodedVideoFrames = (long?)null,
            decodedAudioSampleFrames = (long?)null,
            decodeStatus = "pending",
            longestEncoderWriteMilliseconds = ReadMilliseconds(ref longestEncoderWrite),
            longestDiskWriteMilliseconds = diskWrite,
            longestDiskFlushMilliseconds = diskFlush,
            longestDiskStallMilliseconds = Math.Max(diskWrite, diskFlush),
            audioPacketsToEncoder = Interlocked.Read(ref audioPackets),
            started,
            error = Volatile.Read(ref interruption),
            durableBytes,
            completeClusterBytes = recovery.CompletePrefix,
            lastCompleteClusterTimestampMilliseconds = recovery.LastCompleteClusterTimestampMilliseconds,
            input = new { video.Width, video.Height, video.FrameTicks, video.FieldOrder, audio }
        });
        var pending = checkpoint + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var journal = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                journal.Write(state);
                journal.Flush(flushToDisk: true);
            }
            if (checkpointCreated)
                RecordingFile.ReplaceCheckpoint(pending, checkpoint);
            else
            {
                RecordingFile.Publish(pending, checkpoint);
                checkpointCreated = true;
            }
        }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void RecordDuration(ref long peak, long timestamp)
    {
        var elapsed = Stopwatch.GetElapsedTime(timestamp).Ticks;
        // Each peak has one writer. Checkpoint serialization can read the encoder peak concurrently.
        if (elapsed > Interlocked.Read(ref peak))
            Interlocked.Exchange(ref peak, elapsed);
    }

    private static double ReadMilliseconds(ref long peak) =>
        TimeSpan.FromTicks(Interlocked.Read(ref peak)).TotalMilliseconds;

    private IOException Failure()
    {
        var reason = Volatile.Read(ref interruption) ?? "Live FFmpeg encoding failed.";
        return new IOException($"{reason} Recording prefix: {partial}.{Environment.NewLine}{diagnostics.GetAwaiter().GetResult().Trim()}");
    }

    private void AbortStalledEncoder()
    {
        var start = Volatile.Read(ref writeStarted);
        if (start == 0 || Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(15))
            return;
        if (Volatile.Read(ref writeStarted) != start)
            return;
        RecordInterruption("The software encoder stopped accepting input for 15 seconds.");
        AbortEncoder();
    }

    internal void AbortEncoder()
    {
        try
        {
            if (!encoder.HasExited)
                encoder.Kill();
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        try
        {
            if (!finished)
                Finish(publish: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { /* The live write or explicit finish reports the original failure. */ }
        finally
        {
            watchdog.Dispose();
            AbortEncoder();
            try { writing.GetAwaiter().GetResult(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
            if (interruptedCheckpointPending)
                TrySaveInterruptedCheckpoint();
            encoder.Dispose();
        }
    }
}
