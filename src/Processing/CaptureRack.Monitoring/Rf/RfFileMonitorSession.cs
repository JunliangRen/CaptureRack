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
    private Action<byte[], int, long>? offerSamples;
    private CancellationToken playbackCancellation;
    private RfFileMonitorSnapshot snapshot = new(0, false, 0, null, null);
    private RfMeasurement? pendingMeter;
    private RfFilePlaybackSegment? played;
    private RfMeasurement? submittedSpectrum;
    private long nextSpectrumRequest;
    private bool renderSpectrum = true;
    private bool disposed;

    public RfPlaybackFile File => file;
    /// <summary>Minimum interval between playing FFT windows. Paused, restored and final windows are immediate.</summary>
    public TimeSpan MinimumSpectrumInterval { get; init; }
    public RfFileMonitorSnapshot Snapshot { get { lock (gate) return snapshot; } }
    public RfFftFrame? Spectrum => fft.PeekLatest();
    public (RfFftFrame? Frame, bool Pending) ReadSpectrum() => fft.ReadState();
    public Task WaitForSpectrumAsync() => fft.WhenIdleAsync();

    public bool RenderSpectrum
    {
        get { lock (gate) return renderSpectrum; }
        set
        {
            lock (gate)
            {
                if (renderSpectrum == value) return;
                renderSpectrum = value;
                if (value) RequestSpectrum();
                else
                {
                    submittedSpectrum = null;
                    fft.Reset();
                }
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

    public void Play() => _ = PlayAsync(null, null, CancellationToken.None);

    /// <summary>Completes at EOF, cancellation or the next seek. An explicit position starts a new measurement epoch.
    /// The optional decoder receives borrowed sample blocks synchronously from the same reader.</summary>
    public Task PlayAsync(long? seekPosition, Action<byte[], int, long>? offer, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (seekPosition is { } position)
            {
                ResetPosition(Math.Clamp(position, 0, file.Samples));
                if (snapshot.Position == file.Samples)
                {
                    CancelReader();
                    return worker;
                }
            }
            else if (snapshot.IsPlaying) return worker;
            else if (snapshot.Position == file.Samples) ResetPosition(0);
            StartReader(play: true, offer, cancellationToken);
            return worker;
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
                RequestSpectrum();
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
            return StartReader(resume, resume ? offerSamples : null, resume ? playbackCancellation : CancellationToken.None);
        }
    }

    private void ResetPosition(long position)
    {
        snapshot = new(position, false, snapshot.Epoch + 1, null, null);
        played = null;
        pendingMeter = null;
        submittedSpectrum = null;
        nextSpectrumRequest = 0;
        fft.Reset();
    }

    private void CancelReader()
    {
        active?.Cancel();
        active = null;
        offerSamples = null;
        playbackCancellation = CancellationToken.None;
    }

    private Task StartReader(bool play, Action<byte[], int, long>? offer = null, CancellationToken cancellationToken = default)
    {
        CancelReader();
        long first = snapshot.Position;
        var previous = worker;
        var stop = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : new CancellationTokenSource();
        active = stop;
        offerSamples = offer;
        playbackCancellation = cancellationToken;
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
                    file.Play(first, ffmpeg, Report, offer, stop.Token);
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
                        RequestSpectrum();
                        active = null;
                        offerSamples = null;
                        playbackCancellation = CancellationToken.None;
                    }
                    stop.Dispose();
                }
                ready.TrySetResult();
            }
        }, CancellationToken.None); // Even a superseded reader must run its cleanup and signal readiness.
        return ready.Task;

        void Report(RfMeasurement reading)
        {
            lock (gate)
            {
                if (active != stop) return;
                if (segment is not null) reading = segment.Report(reading);
                snapshot = snapshot with { Position = segment?.Position ?? first, Measurement = reading };
                pendingMeter = reading.IncludePeaksSince(pendingMeter);
                RequestSpectrum(paced: play);
            }
            ready.TrySetResult();
        }
    }

    private void RequestSpectrum(bool paced = false)
    {
        if (!renderSpectrum || (played?.SpectrumWindow ?? snapshot.Measurement) is not { A.Trace.Length: >= 4 } reading ||
            ReferenceEquals(reading, submittedSpectrum)) return;
        long now = Environment.TickCount64;
        if (paced && now < nextSpectrumRequest) return;
        nextSpectrumRequest = now + (long)MinimumSpectrumInterval.TotalMilliseconds;
        submittedSpectrum = reading;
        fft.Request(reading.A.Trace, reading.B?.Trace, reading.FullScale, file.Rate);
    }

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
