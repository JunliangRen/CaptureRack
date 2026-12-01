using CaptureRack.Monitoring.Rf;

namespace CaptureRack.SignalCapture;

public sealed record RtlIqReport(RtlSdrDevice Device, uint CenterFrequencyHz, int SampleRateHz,
    long ReceivedIqPairs, long AcceptedIqPairs, long WrittenIqPairs, int QueueOverflows, long? DeviceDroppedIqPairs, string? Error);

/// <summary>One receiver open for the entire monitoring session. A stopped clip drains independently.</summary>
public sealed class RtlIqMonitor : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly RfRecording input;
    private readonly RfPreviewSession preview;
    private readonly RfFftAnalyzer fft = new();
    private readonly HashSet<Task> writers = [];
    private RtlIqClip? current;
    private RfMeasurement? pending, latest;
    private Task? shutdown;
    private int vga = -1;

    public RtlIqMonitor(RtlSdrDevice device, uint frequency = 1_500_000, int sampleRate = RfRecording.DefaultRtlSampleRate)
        : this(device, frequency, sampleRate, null) { }

    internal RtlIqMonitor(RtlSdrDevice device, uint frequency, int sampleRate,
        Action<Action<byte[], int>, CancellationToken>? read)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfZero(frequency);
        input = new(null, device, false, frequency, false, RfFileFormat.Raw, RtlSampleRate: sampleRate);
        preview = new(input);
        Completion = Task.Run(() =>
        {
            if (read == null) preview.Run(ReadVga, Report, stop.Token);
            else preview.Run(read, Report, stop.Token);
        });
    }

    private int? ReadVga()
    {
        int value = Volatile.Read(ref vga);
        return value >= 0 ? value : null;
    }

    public Task Completion { get; }

    public void SetVga(int value)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)value, 8u);
        Volatile.Write(ref vga, value);
    }

    private void Report(RfMeasurement reading)
    {
        lock (gate)
        {
            latest = reading;
            pending = reading.IncludePeaksSince(pending);
        }
    }

    public RfMeasurement? Latest { get { lock (gate) return latest; } }

    public RfMeasurement? TakeMeasurement()
    {
        lock (gate)
        {
            var result = pending;
            pending = null;
            return result;
        }
    }

    public RfFftFrame? ReadSpectrum(RfMeasurement? fresh)
    {
        if (fresh?.B is { } q) fft.Request(fresh.A.Trace, q.Trace, fresh.FullScale, input.RtlSampleRate);
        return fft.PeekLatest();
    }

    public RtlIqClip StartClip(string prefix)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(shutdown != null, this);
            if (current != null || latest == null || Completion.IsCompleted) throw new InvalidOperationException("Receiver is not ready to record.");
            var clip = new RtlIqClip(prefix + input.Suffix);
            current = clip;
            clip.Completion = Task.Run(() =>
            {
                try
                {
                    preview.Record(prefix, null, clip.Token, null, () => clip.Attached.TrySetResult(), Detach);
                }
                catch (Exception ex) { clip.Attached.TrySetException(ex); throw; }
                finally
                {
                    Detach();
                    clip.Finish();
                }
                void Detach()
                {
                    lock (gate)
                    {
                        if (current == clip) current = null;
                        clip.Detached.TrySetResult();
                    }
                }
            });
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
            return new(shutdown);
        }
    }

    private async Task ShutdownAsync(RtlIqClip? clip, Task[] draining)
    {
        // The cancellation callback wakes the preview lock. Never run it under gate.
        if (clip != null) await clip.StopAsync().ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(draining.Append(Completion)).ConfigureAwait(false); }
        finally { stop.Dispose(); }
    }
}

public sealed class RtlIqClip
{
    internal RtlIqClip(string path)
    {
        Path = path;
        Token = stop.Token;
    }
    private readonly CancellationTokenSource stop = new();
    internal TaskCompletionSource Attached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Detached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
}
