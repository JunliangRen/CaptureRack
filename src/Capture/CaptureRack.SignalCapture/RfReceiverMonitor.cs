using CaptureRack.Monitoring.Rf;

namespace CaptureRack.SignalCapture;

/// <summary>One receiver open for the entire monitoring session. A stopped clip drains independently.</summary>
public class RfReceiverMonitor : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly RfRecording input;
    private readonly RfPreviewSession preview;
    private readonly HashSet<Task> writers = [];
    private readonly RfRampVerificationQueue checks = new();
    private RfReceiverClip? current;
    private Task? shutdown;
    private int vga = -1;

    private readonly string? ffmpeg;
    public RfReceiverMonitor(RfRecording request, string? ffmpeg) : this(request, ffmpeg, null) { }

    internal RfReceiverMonitor(RfRecording request, string? ffmpeg, Action<Action<byte[], int>, CancellationToken>? read)
    {
        if ((request.Rtl is null) == (request.Ddd is null)) throw new ArgumentException("Select one RF receiver.");
        if (request.Rtl != null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.RtlSampleRate);
            ArgumentOutOfRangeException.ThrowIfZero(request.Frequency);
        }
        this.ffmpeg = ffmpeg;
        input = request;
        Readings = new(input.HardwareRate);
        preview = new(input);
        Completion = Task.Run(() =>
        {
            if (read == null) preview.Run(ReadVga, Readings.Report, stop.Token, OfferPreview);
            else preview.Run(read, Readings.Report, stop.Token, OfferPreview);
        });
    }

    private int? ReadVga()
    {
        int value = Volatile.Read(ref vga);
        return value >= 0 ? value : null;
    }

    public Task Completion { get; }
    public int SampleRate => input.HardwareRate;
    // The capture thread lends this block until the handler returns.
    public event Action<byte[], int, long>? PreviewSamples;
    private void OfferPreview(byte[] bytes, int size, long first) => PreviewSamples?.Invoke(bytes, size, first);

    public void SetVga(int value)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)value, 8u);
        Volatile.Write(ref vga, value);
    }

    public RfReceiverReadings Readings { get; }
    public RfMeasurement? Latest => Readings.Latest;
    public RfMeasurement? TakeMeasurement() => Readings.TakeMeasurement();
    public RfFftFrame? ReadSpectrum(RfMeasurement? fresh) => Readings.ReadSpectrum(fresh);
    public RfFftFrame? ReadDisplaySpectrum() => Readings.ReadDisplaySpectrum();

    internal virtual RfReceiverClip CreateClip(string path) => new(path);

    public RfReceiverClip StartClip(string prefix) => StartClip(prefix, createDirectory: false);

    public RfReceiverClip StartClip(string prefix, bool createDirectory) => StartClip(prefix, createDirectory, checks);

    public RfReceiverClip StartClip(string prefix, bool createDirectory, RfRampVerificationQueue verification)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(shutdown != null, this);
            if (current != null || Latest == null || Completion.IsCompleted) throw new InvalidOperationException("Receiver is not ready to record.");
            if (input.Flac && string.IsNullOrWhiteSpace(ffmpeg)) throw new IOException("Install FFmpeg to record RF FLAC.");
            var clip = CreateClip(prefix + input.Suffix);
            current = clip;
            clip.BeginAttached(preview, prefix, ffmpeg, verification, createDirectory, Detach, clip.Token);

            void Detach()
            {
                lock (gate)
                {
                    if (current == clip) current = null;
                    clip.Detached.TrySetResult();
                }
            }
            writers.Add(clip.Completion);
            _ = clip.Completion.ContinueWith(task =>
            {
                lock (gate) writers.Remove(task);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return clip;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (shutdown == null)
            {
                var clip = current;
                Task[] draining = [.. writers];
                shutdown = Task.Run(() => ShutdownAsync(clip, draining));
            }
            GC.SuppressFinalize(this);
            return new(shutdown);
        }
    }

    private async Task ShutdownAsync(RfReceiverClip? clip, Task[] draining)
    {
        // The cancellation callback wakes the preview lock. Never run it under gate.
        if (clip != null) await clip.StopAsync().ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(draining.Append(Completion)).ConfigureAwait(false); }
        finally { stop.Dispose(); }
    }
}

public class RfReceiverClip
{
    internal RfReceiverClip(string path)
    {
        Path = path;
        Token = stop.Token;
    }
    private readonly CancellationTokenSource stop = new();
    internal TaskCompletionSource Attached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Detached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool OwnsMedia { get; set; }
    internal bool OwnsReport { get; set; }
    internal long? VerifiedSamples { get; set; }
    internal Task PreviousVerification { get; private set; } = Task.CompletedTask;
    internal TaskCompletionSource<bool> WriterFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long inputSamples;
    private RfReceiverReadings? DirectReadings { get; init; }
    internal Action<RfMeasurement>? Progress { private get; init; }

    internal void Measure(RfMeasurement reading)
    {
        Interlocked.Exchange(ref inputSamples, reading.Frames);
        DirectReadings?.Report(reading);
        // The first sample belongs to this clip even if a presentation callback fails.
        if (!Ready.IsCompleted) Attach();
        Progress?.Invoke(reading);
    }

    public long InputSamples => Interlocked.Read(ref inputSamples);
    internal CancellationToken Token { get; }
    public string Path { get; }
    public Task Ready => Attached.Task;
    public Task Completion { get; internal set; } = Task.CompletedTask;
    public Task StopAsync()
    {
        lock (stop)
            if (!Detached.Task.IsCompleted) stop.Cancel();
        return Detached.Task;
    }
    internal void Finish() { lock (stop) stop.Dispose(); }

    public static RfReceiverClip StartDirect(RfRecording request, string prefix, string? ffmpeg,
        Func<int?> vga, RfReceiverReadings readings) => StartDirect(request, prefix, ffmpeg, vga, readings, new());

    public static RfReceiverClip StartDirect(RfRecording request, string prefix, string? ffmpeg,
        Func<int?> vga, RfReceiverReadings readings, RfRampVerificationQueue verification)
    {
        var clip = new RfReceiverClip(prefix + request.Suffix) { DirectReadings = readings };
        clip.BeginDirect(request.Capture, prefix, ffmpeg, vga, verification, createDirectory: true, clip.Token);
        return clip;
    }

    internal delegate RfRampQc? DirectWriter(string prefix, string? ffmpeg, Func<int?> vga, Action<RfMeasurement> report,
        Action? mediaOpened, Action? reportOpened, CancellationToken token);

    private void OwnMedia() => OwnsMedia = true;
    private void OwnReport() => OwnsReport = true;
    private void Attach() => Attached.TrySetResult();
    private void Detach() => Detached.TrySetResult();

    // A direct open can succeed without delivering samples. Only Measure signals readiness here.
    internal void BeginDirect(DirectWriter write, string prefix, string? ffmpeg, Func<int?> vga,
        RfRampVerificationQueue verification, bool createDirectory, CancellationToken token) =>
        Begin(() => write(prefix, ffmpeg, vga, Measure, OwnMedia, OwnReport, token), Detach, verification, createDirectory);

    // A live receiver accepts its writer before the next USB block arrives.
    internal void BeginAttached(RfPreviewSession preview, string prefix, string? ffmpeg,
        RfRampVerificationQueue verification, bool createDirectory, Action? detach, CancellationToken token)
    {
        detach ??= Detach;
        Begin(() => preview.Record(prefix, ffmpeg, token, Measure, Attach, detach, OwnMedia, OwnReport),
            detach, verification, createDirectory);
    }

    internal void Begin(Func<RfRampQc?> write, Action detach, RfRampVerificationQueue verification, bool createDirectory = false)
    {
        Completion = Task.Run(async () =>
        {
            try
            {
                if (createDirectory) Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
                var qc = write();
                if (!Detached.Task.IsCompleted) detach();
                if (qc != null)
                {
                    var (previous, result) = verification.Enqueue(() =>
                    {
                        qc.VerifyAndPublish(count => VerifiedSamples = count);
                        return Task.CompletedTask;
                    });
                    PreviousVerification = previous;
                    WriterFinished.TrySetResult(true);
                    await result.ConfigureAwait(false);
                }
            }
            catch (Exception ex) { Attached.TrySetException(ex); throw; }
            finally
            {
                if (!Detached.Task.IsCompleted) detach();
                WriterFinished.TrySetResult(false);
                Finish();
            }
        });
    }
}
