using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Rf;

public sealed record RfFileMonitorSnapshot(long Position, bool IsPlaying, long Epoch, RfMeasurement? Measurement, string? Error);

/// <summary>Owns the paced RF reader, the paused sample window and the measurements for a single open file.</summary>
public sealed class RfFileMonitorSession(RfPlaybackFile file, string? ffmpeg) : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly RfFftAnalyzer fft = new();
    private Task worker = Task.CompletedTask;
    private CancellationTokenSource? active;
    private RfFileMonitorSnapshot snapshot = new(0, false, 0, null, null);
    private RfMeasurement? pendingMeter;
    private RfFilePlaybackSegment? played;
    private bool renderSpectrum = true;
    private bool disposed;

    public RfFileMonitorSnapshot Snapshot { get { lock (gate) return snapshot; } }
    public RfFftFrame? Spectrum => fft.PeekLatest();
    public (RfFftFrame? Frame, bool Pending) ReadSpectrum() => fft.ReadState();

    public bool RenderSpectrum
    {
        get { lock (gate) return renderSpectrum; }
        set
        {
            lock (gate)
            {
                if (renderSpectrum == value) return;
                renderSpectrum = value;
                if (value && (played?.SpectrumWindow ?? snapshot.Measurement) is { } reading)
                    RequestSpectrum(reading);
                else
                    fft.Reset();
            }
        }
    }

    public RfMeasurement? TakeMeterReading()
    {
        lock (gate)
        {
            var reading = pendingMeter;
            pendingMeter = null;
            return reading;
        }
    }

    public void Play()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (snapshot.IsPlaying) return;
            if (snapshot.Position == file.Samples) ResetPosition(0);
            StartReader(play: true);
        }
    }

    public Task PauseAsync()
    {
        lock (gate)
        {
            if (snapshot.IsPlaying)
            {
                CancelReader();
                snapshot = snapshot with { IsPlaying = false };
            }
            return worker;
        }
    }

    /// <summary>Completes after the new window is reported, or when the operation ends or is superseded.</summary>
    public Task SeekAsync(long position)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            bool resume = snapshot.IsPlaying;
            ResetPosition(Math.Clamp(position, 0, file.Samples));
            if (snapshot.Position == file.Samples)
            {
                CancelReader();
                return worker;
            }
            return StartReader(resume);
        }
    }

    private void ResetPosition(long position)
    {
        snapshot = new(position, false, snapshot.Epoch + 1, null, null);
        played = null;
        pendingMeter = null;
        fft.Reset();
    }

    private void CancelReader()
    {
        active?.Cancel();
        active = null;
    }

    private Task StartReader(bool play)
    {
        CancelReader();
        long first = snapshot.Position;
        var previous = worker;
        var stop = new CancellationTokenSource();
        active = stop;
        snapshot = snapshot with { IsPlaying = play, Error = null };
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var segment = play ? played = new(first, file.Rate, played) : null;
        worker = Task.Run(async () =>
        {
            try
            {
                // A new seek can supersede a reader still closing its FFmpeg pipe. Do not start
                // another decoder until that reader has released the file and process.
                await previous.ConfigureAwait(false);
                stop.Token.ThrowIfCancellationRequested();
                if (play)
                    file.Play(first, ffmpeg, Report, null, stop.Token);
                else if (file.ReadWindow(first, ffmpeg, stop.Token) is { } window)
                    Report(window);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                lock (gate)
                    if (active == stop)
                        snapshot = snapshot with { Error = ex.Message };
            }
            finally
            {
                lock (gate)
                {
                    if (active == stop)
                    {
                        snapshot = snapshot with { IsPlaying = false };
                        active = null;
                    }
                    stop.Dispose();
                }
                ready.TrySetResult();
            }
        });
        return ready.Task;

        void Report(RfMeasurement reading)
        {
            lock (gate)
            {
                if (active != stop) return;
                if (segment is not null) reading = segment.Report(reading);
                snapshot = snapshot with { Position = segment?.Position ?? first, Measurement = reading };
                pendingMeter = reading.IncludePeaksSince(pendingMeter);
                if (renderSpectrum) RequestSpectrum(segment?.SpectrumWindow ?? reading);
            }
            ready.TrySetResult();
        }
    }

    private void RequestSpectrum(RfMeasurement reading) =>
        fft.Request(reading.A.Trace, reading.B?.Trace, reading.FullScale, file.Rate);

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (!disposed)
            {
                disposed = true;
                CancelReader();
                ResetPosition(snapshot.Position);
            }
            return new(worker);
        }
    }
}
