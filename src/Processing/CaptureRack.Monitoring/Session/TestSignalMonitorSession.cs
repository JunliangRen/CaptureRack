using System.Diagnostics;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.TestSignals;

namespace CaptureRack.Monitoring.Session;

/// <summary>One run of the test receiver. A single display consumer takes the newest completed picture.</summary>
public sealed class TestSignalMonitorSession : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly ManualResetEventSlim stop = new();
    private readonly PreviewFeed feed = new();
    private StereoLevels? audioLevels;
    private bool stopped;

    private TestSignalMonitorSession(TestSignalScenario scenario, bool renderScopes)
    {
        feed.RenderScopes = renderScopes;
        Completion = Task.Factory.StartNew(() => Run(scenario), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public static TestSignalMonitorSession Start(TestSignalScenario scenario, bool renderScopes = false) =>
        new(scenario, renderScopes);

    public Task Completion { get; }

    public bool RenderScopes
    {
        get => feed.RenderScopes;
        set => feed.RenderScopes = value;
    }

    public void SetScopeDisplaySize(double waveformWidth, double waveformHeight, double vectorSide, double scale) =>
        feed.SetScopeDisplaySize(waveformWidth, waveformHeight, vectorSide, scale);

    /// <summary>Copies or paints scope pixels synchronously while the display buffer is owned by the visitor.</summary>
    public void VisitScopes(Action<VideoScopes> visitor)
    {
        lock (gate)
        {
            if (!stopped && RenderScopes)
                feed.VisitScopes(visitor);
        }
    }

    public bool TryTakeLatest(ref PreviewFrame? frame)
    {
        lock (gate)
            return !stopped && feed.TryTakeLatest(ref frame);
    }

    public StereoLevels? AudioLevels
    {
        get
        {
            lock (gate)
                return stopped ? null : Volatile.Read(ref audioLevels);
        }
    }

    public Task StopAsync()
    {
        lock (gate)
        {
            if (!stopped)
            {
                stopped = true;
                stop.Set();
            }
        }
        return Completion;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private void Run(TestSignalScenario scenario)
    {
        try
        {
            var signal = new TestSignalGenerator(scenario);
            var meter = new StereoMonitor(CaptureAudioFormat.Pcm32, TestSignalGenerator.SampleRate, channels: signal.Channels);
            var frameSeconds = (double)TestSignalGenerator.FrameDuration / TestSignalGenerator.TimeScale;
            var fieldInterval = (long)Math.Round(Stopwatch.Frequency * frameSeconds / 2);
            var clock = Stopwatch.StartNew();
            for (long index = 0; !stop.IsSet; index++)
            {
                var delay = TimeSpan.FromSeconds(index * frameSeconds) - clock.Elapsed;
                if (delay > TimeSpan.Zero && stop.Wait(delay))
                    break;

                signal.Render(index);
                var samples = signal.AudioSamples;
                for (var offset = 0; offset < samples.Length; offset += signal.Channels)
                    meter.AddFrame(samples.Slice(offset, signal.Channels));
                Volatile.Write(ref audioLevels, meter.ReadMeterLevels());
                if (signal.HasVideo)
                    PublishPicture(signal, fieldInterval);
            }
        }
        finally
        {
            lock (gate)
            {
                stopped = true;
                stop.Dispose();
            }
            feed.Dispose();
        }
    }

    private unsafe void PublishPicture(TestSignalGenerator signal, long fieldInterval)
    {
        var bytes = signal.VideoBytes;
        // Offer copies the generator's reusable raw buffer before this pin expires.
        fixed (byte* data = bytes)
            feed.Offer((IntPtr)data, TestSignalGenerator.Width, TestSignalGenerator.Height,
                TestSignalGenerator.RowBytes, (ulong)bytes.Length, signal.NoInput,
                CapturePixelFormat.V210, TestSignalGenerator.FieldDominance);
        feed.ConvertLatest(10, fieldInterval, displayAspectRatio: 4d / 3, sourceTag: signal.FrameIndex);
    }
}
