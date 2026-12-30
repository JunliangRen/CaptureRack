using System.Numerics;
using CaptureRack.Audio;
using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Rf;

public sealed record RfFftFrame(float[] Levels, double StartHz, double EndHz, bool IsIq, long Sequence);

// Computes Hann-windowed RF spectra on a single coalesced background worker so the UI thread
// never stalls on FFT math while still delivering the latest calibrated trace.
public sealed class RfFftAnalyzer
{
    private readonly record struct RequestData(int[] Trace, int[]? Q, int FullScale, int Rate, long Epoch);

    public static TimeSpan DisplayInterval { get; } = TimeSpan.FromMilliseconds(40);
    private readonly Lock gate = new();
    private readonly TimeProvider clock;
    private long? lastRequest;
    private RequestData? pending;
    private RequestData? accepted;
    private RfFftFrame? latest;
    private bool running;
    private TaskCompletionSource? idle;
    private long epoch;
    private long sequence;

    // Owned exclusively by the single active worker loop.
    private double[]? window;
    private double windowSum;
    private Complex[]? fftBuffer;

    public RfFftAnalyzer() : this(TimeProvider.System) { }

    internal RfFftAnalyzer(TimeProvider clock) => this.clock = clock;

    // Requests borrow both arrays: callers supply a completed, immutable sample window.
    public void Request(int[] trace, int[]? q, int fullScale, int rate) =>
        Queue(trace, q, fullScale, rate, TimeSpan.Zero, onlyIfChanged: false);

    public bool TryRequestLatest(RfMeasurement measurement, int rate, TimeSpan minimumInterval) =>
        TryRequestLatest(measurement.A.Trace, measurement.B?.Trace, measurement.FullScale, rate, minimumInterval);

    // Display polls may see the same immutable window after input stops or a layout changes.
    public bool TryRequestLatest(int[] trace, int[]? q, int fullScale, int rate, TimeSpan minimumInterval) =>
        Queue(trace, q, fullScale, rate, minimumInterval, onlyIfChanged: true);

    private bool Queue(int[] trace, int[]? q, int fullScale, int rate, TimeSpan minimumInterval, bool onlyIfChanged)
    {
        if (trace.Length < 4 || rate <= 0 || fullScale <= 0)
            return false;

        bool startWorker;
        lock (gate)
        {
            var request = new RequestData(trace, q, fullScale, rate, epoch);
            if (onlyIfChanged && accepted == request) return false;
            long now = clock.GetTimestamp();
            if (lastRequest is { } previous && clock.GetElapsedTime(previous, now) < minimumInterval) return false;
            lastRequest = now;
            pending = accepted = request;
            startWorker = !running;
            if (startWorker)
                running = true;
        }

        if (startWorker)
            _ = Task.Run(ProcessLoop);
        return true;
    }

    public RfFftFrame? TryTakeLatest(ref long seenSequence)
    {
        lock (gate)
        {
            if (latest is not { } frame || frame.Sequence == seenSequence)
                return null;
            seenSequence = frame.Sequence;
            return frame;
        }
    }

    public RfFftFrame? PeekLatest()
    {
        lock (gate)
            return latest;
    }

    internal (RfFftFrame? Frame, bool Pending) ReadState()
    {
        lock (gate)
            return (latest, running);
    }

    internal Task WhenIdleAsync()
    {
        lock (gate)
            return running ? (idle ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task : Task.CompletedTask;
    }

    public void Reset()
    {
        lock (gate)
        {
            epoch++;
            lastRequest = null;
            accepted = null;
            pending = null;
            latest = null;
        }
    }

    public static RfFftFrame Compute(ReadOnlySpan<int> trace, ReadOnlySpan<int> q, int fullScale, int rate, long sequence = 0)
    {
        if (trace.Length < 4)
            throw new ArgumentException("At least four RF samples are required.", nameof(trace));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fullScale);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);

        double[]? localWindow = null;
        double localWindowSum = 0;
        Complex[]? localBuffer = null;
        return ComputeCore(trace, q, fullScale, rate, sequence, ref localWindow, ref localWindowSum, ref localBuffer);
    }

    private void ProcessLoop()
    {
        while (true)
        {
            RequestData work;
            lock (gate)
            {
                if (pending is not { } next)
                {
                    running = false;
                    idle?.TrySetResult();
                    idle = null;
                    return;
                }
                work = next;
                pending = null;
            }

            var qSpan = work.Q is { } q ? q.AsSpan() : ReadOnlySpan<int>.Empty;
            var result = ComputeCore(work.Trace, qSpan, work.FullScale, work.Rate, 0,
                ref window, ref windowSum, ref fftBuffer);

            lock (gate)
            {
                if (work.Epoch == epoch)
                    latest = result with { Sequence = ++sequence };
            }
        }
    }

    private static RfFftFrame ComputeCore(ReadOnlySpan<int> trace, ReadOnlySpan<int> q, int fullScale, int rate, long sequence,
        ref double[]? window, ref double windowSum, ref Complex[]? fftBuffer)
    {
        int length = 1 << BitOperations.Log2((uint)trace.Length);
        if (window is null || window.Length != length)
        {
            window = new double[length];
            double sum = 0;
            double scaleFactor = 2 * Math.PI / (length - 1);
            for (int i = 0; i < length; i++)
            {
                double w = 0.5 - 0.5 * Math.Cos(scaleFactor * i);
                window[i] = w;
                sum += w;
            }
            windowSum = sum;
            fftBuffer = new Complex[length];
        }

        var bins = fftBuffer!;
        bool hasQ = !q.IsEmpty;
        double invFullScale = 1.0 / fullScale;
        for (int i = 0; i < length; i++)
        {
            double factor = window[i] * invFullScale;
            bins[i] = new Complex(trace[i] * factor, (hasQ && i < q.Length ? q[i] : 0) * factor);
        }

        StereoMonitor.ForwardFft(bins);
        int half = length / 2;
        int binCount = hasQ ? length + 1 : half + 1;
        const double floor = -120;
        var levels = new float[binCount];
        double invWindowSum = 1.0 / windowSum;
        for (int i = 0; i < binCount; i++)
        {
            int bin = hasQ ? (i + half) % length : i;
            double gain = !hasQ && i != 0 && i != half ? 2 : 1;
            levels[i] = (float)Math.Max(floor, 20 * Math.Log10(bins[bin].Magnitude * gain * invWindowSum));
        }

        double start = hasQ ? -rate / 2d : 0;
        double end = rate / 2d;
        return new RfFftFrame(levels, start, end, hasQ, sequence);
    }
}
