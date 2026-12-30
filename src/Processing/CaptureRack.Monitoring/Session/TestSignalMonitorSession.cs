using System.Diagnostics;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.TestSignals;
using CaptureRack.Monitoring.Video;
using CaptureRack.Recording;

namespace CaptureRack.Monitoring.Session;

public readonly record struct TestSignalEvents(bool? NoInput, long NoInputFrames, long MissingFrames,
    long PreviewSkippedFrames, long SignalLossCount, TimeSpan SignalLossDuration, IReadOnlyList<CaptureEvent> Events);

/// <summary>One run of the test receiver. A single display consumer takes the newest completed picture.</summary>
public sealed class TestSignalMonitorSession : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly Lock displayGate = new();
    private readonly ManualResetEventSlim stop = new();
    private readonly PreviewFeed feed = new();
    private readonly FrameTimeline timeline = new(TestSignalGenerator.FrameDuration, TestSignalGenerator.TimeScale);
    private StereoLevels? audioLevels;
    private volatile SpectrumDisplay? spectrumDisplay;
    private readonly TestSignalScenario scenario;
    private readonly SpeakerMonitor? speaker;
    private int monitorRoute;
    private TestSignalRecording? recording;
    private bool readableFrame;
    private bool noInput;
    private long noInputFrames;
    private long deliveredFrames;
    private long audioPackets;
    private TimeSpan lastElapsed;
    private volatile bool stopped;
    private CaptureRack.Core.CaptureAudioInfo? audioInfo;
    public CaptureRack.Core.CaptureAudioInfo? AudioInfo => Volatile.Read(ref audioInfo);

    private TestSignalMonitorSession(TestSignalScenario scenario, bool renderScopes, SpeakerMonitor? speaker, AudioMonitorRoute route)
    {
        this.scenario = scenario;
        this.speaker = speaker;
        MonitorRoute = route;
        feed.RenderScopes = renderScopes;
        Completion = Task.Factory.StartNew(Run, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public static TestSignalMonitorSession Start(TestSignalScenario scenario, bool renderScopes = false) =>
        new(scenario, renderScopes, null, AudioMonitorRoute.Default);

    /// <summary>The caller owns the speaker and controls its device, gain and lifetime.</summary>
    public static TestSignalMonitorSession Start(TestSignalScenario scenario, SpeakerMonitor speaker,
        AudioMonitorRoute route, bool renderScopes = false) => new(scenario, renderScopes, speaker, route);

    public AudioMonitorRoute MonitorRoute
    {
        get => AudioMonitorRoute.Unpack(Volatile.Read(ref monitorRoute));
        set => Volatile.Write(ref monitorRoute, value.Pack());
    }

    public void SetPreviewDisplay(PreviewDeinterlaceMode deinterlace, PreviewColorMatrix matrix)
    {
        feed.DeinterlaceMode = deinterlace;
        feed.ColorMatrix = matrix;
    }

    public Task Completion { get; }

    public bool CanStartRecording
    {
        get
        {
            lock (gate)
                return !stopped && readableFrame && (recording is null || recording.Completion.IsCompleted);
        }
    }

    // 64 queued frame/PCM pairs cover 2.14 s at 30000/1001 fps and rent at most 64 MiB for the test signal.
    internal const int EncodedQueueCapacity = 64;

    public TestSignalRecording StartRecording(string outputPath) => StartRecording(outputPath, TestSignalWriter.MovieQueueCapacity, null);

    public TestSignalRecording StartRecording(string outputPath, RecordingOutput output) => output switch
    {
        RecordingOutput.Native => StartRecording(outputPath),
        RecordingOutput.Ffv1 => StartRecording(outputPath, TestSignalRecording.Ffv1Pcm),
        _ when Enum.IsDefined(output) => StartRecording(outputPath, new RecordingEncoding(output)),
        _ => throw new ArgumentOutOfRangeException(nameof(output))
    };

    public TestSignalRecording StartRecording(string outputPath, RecordingEncoding encoding) => encoding.IsSoftware
        ? StartRecording(EncodedQueueCapacity, () => TestSignalRecording.OpenEncoded(outputPath, scenario, encoding: encoding))
        : StartRecording(outputPath);

    internal TestSignalRecording StartRecording(string outputPath, int capacity, Func<string, Stream>? openStaging) =>
        StartRecording(capacity, () => TestSignalRecording.Open(outputPath, openStaging));

    internal TestSignalRecording StartRecording(int capacity, Func<TestSignalRecording.Destination> open)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        lock (gate)
            EnsureReady();
        // Opening a destination can block. Keep filesystem calls outside the receiver lock.
        var file = open();
        try
        {
            lock (gate)
            {
                EnsureReady();
                return recording = new TestSignalRecording(file, scenario, lastElapsed, noInput, capacity);
            }
        }
        catch (Exception ex)
        {
            try
            {
                file.DiscardUnstarted();
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Could not start the recording: {ex.Message} Could not clean up '{file.Staging}': {cleanup.Message}", ex);
            }
            throw;
        }
    }

    private void EnsureReady()
    {
        if (stopped || !readableFrame || recording is { Completion.IsCompleted: false })
            throw new InvalidOperationException("A running preview with a readable frame and no active recording is required.");
    }

    public Task<TestSignalRecordedClip> StopRecordingAsync()
    {
        lock (gate)
            return recording?.Complete() ?? throw new InvalidOperationException("There is no recording to stop.");
    }

    public bool RenderScopes
    {
        get => feed.RenderScopes;
        set => feed.RenderScopes = value;
    }

    public void SetScopeDisplaySize(VideoScopeDisplaySize size) => feed.SetScopeDisplaySize(size);

    public void SetScopeDisplaySize(double waveformWidth, double waveformHeight, double vectorSide, double scale) =>
        feed.SetScopeDisplaySize(waveformWidth, waveformHeight, vectorSide, scale);

    public void SetScopeDisplayMode(VideoScopeWaveformMode mode, bool ireScale)
    {
        feed.ScopeWaveformMode = mode;
        feed.ScopeIreScale = ireScale;
    }

    /// <summary>Copies or paints scope pixels synchronously while the display buffer is owned by the visitor.</summary>
    public void VisitScopes(Action<VideoScopes> visitor)
    {
        lock (displayGate)
        {
            if (!stopped && RenderScopes)
                feed.VisitScopes(visitor);
        }
    }

    public bool TryTakeLatest(ref PreviewFrame? frame)
    {
        lock (displayGate)
            return !stopped && feed.TryTakeLatest(ref frame);
    }

    public StereoLevels? AudioLevels => stopped ? null : Volatile.Read(ref audioLevels);

    // A fresh display slot prevents an FFT from publishing into a reopened layout.
    private sealed class SpectrumDisplay
    {
        public volatile StereoLevels? Latest;
    }

    public bool RenderSpectrum
    {
        get => spectrumDisplay is not null;
        set
        {
            if (RenderSpectrum != value)
                spectrumDisplay = value ? new SpectrumDisplay() : null;
        }
    }

    public StereoLevels? AudioSpectrum => !stopped && spectrumDisplay?.Latest is { } levels &&
        levels.MonitorRoute == MonitorRoute.ClampForChannels(levels.ChannelCount) ? levels : null;

    public IReadOnlyList<CaptureRack.App.TelemetryMetric> ReadMetrics(Func<string, string> localize, IFormatProvider culture)
    {
        long delivered, absent, missing, skipped, audio;
        lock (gate)
            (delivered, absent, missing, skipped, audio) = (deliveredFrames, noInputFrames, timeline.MissingFrames, feed.SkippedFrames, audioPackets);
        return CaptureRack.App.VideoTelemetry.Format(delivered - absent, absent, missing, skipped, audio, localize, culture);
    }

    public TestSignalEvents ReadEvents()
    {
        lock (gate)
            return new(readableFrame ? noInput : null, noInputFrames, timeline.MissingFrames, feed.SkippedFrames,
                timeline.SignalLossCount, timeline.SignalLossDuration(lastElapsed), timeline.Events());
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

    private void Run()
    {
        string? failure = null;
        Task previewWorker = Task.CompletedTask;
        Task spectrumWorker = Task.CompletedTask;
        try
        {
            var signal = new TestSignalGenerator(scenario);
            var meter = new StereoMonitor(CaptureAudioFormat.Pcm32, TestSignalGenerator.SampleRate, channels: signal.Channels)
            {
                Route = MonitorRoute
            };
            var frameSeconds = (double)TestSignalGenerator.FrameDuration / TestSignalGenerator.TimeScale;
            var fieldInterval = (long)Math.Round(Stopwatch.Frequency * frameSeconds / 2);
            previewWorker = Task.Factory.StartNew(() => ConvertPictures(fieldInterval), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var clock = Stopwatch.StartNew();
            for (long index = 0; !stop.IsSet; index++)
            {
                var delay = TimeSpan.FromSeconds(index * frameSeconds) - clock.Elapsed;
                if (delay > TimeSpan.Zero && stop.Wait(delay))
                    break;

                if (previewWorker.IsFaulted)
                    previewWorker.GetAwaiter().GetResult();
                signal.Render(index);
                lock (gate)
                {
                    lastElapsed = signal.Elapsed;
                    if (audioPackets++ == 0)
                        Volatile.Write(ref audioInfo, new("PCM", 32, TestSignalGenerator.SampleRate, signal.Channels,
                            32L * TestSignalGenerator.SampleRate * signal.Channels));
                    if (signal.HasVideo)
                    {
                        readableFrame = true;
                        deliveredFrames++;
                        noInput = signal.NoInput;
                        if (noInput) noInputFrames++;
                        timeline.Observe(signal.FrameIndex * TestSignalGenerator.FrameDuration, noInput, lastElapsed);
                    }
                    recording?.Offer(signal);
                }
                var samples = signal.AudioSamples;
                var route = MonitorRoute.ClampForChannels(signal.Channels);
                if (route != meter.Route)
                {
                    speaker?.Reset();
                    meter.SwitchSpectrumRoute(route);
                }
                for (var offset = 0; offset < samples.Length; offset += signal.Channels)
                    meter.AddFrame(samples.Slice(offset, signal.Channels));
                // The generator never waits for the FFT. If it is still busy, the next available
                // analysis uses the newest window, while meters and recording keep every packet.
                if (spectrumDisplay is { } display && spectrumWorker.IsCompleted && meter.Read() is { } window)
                {
                    spectrumWorker.GetAwaiter().GetResult();
                    Volatile.Write(ref audioLevels, window.Level);
                    spectrumWorker = Task.Run(() => { display.Latest = window.Analyze(); });
                }
                else
                    Volatile.Write(ref audioLevels, meter.ReadMeterLevels());
                speaker?.SubmitInterleavedPcm32(samples, signal.Channels, route, meter.Layout, meter.ActivePairMask);
                if (signal.HasVideo)
                    OfferPicture(signal);
            }
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            throw;
        }
        finally
        {
            Task<TestSignalRecordedClip>? finishing;
            lock (gate)
            {
                stopped = true;
                finishing = recording?.Complete(failure);
                stop.Dispose();
            }
            try
            {
                Task.WhenAll(spectrumWorker, previewWorker).GetAwaiter().GetResult();
            }
            finally
            {
                feed.Dispose();
                // The segment's Completion reports any file error. Closing a receiver also waits for its writer.
                if (finishing is not null)
                {
                    try { finishing.GetAwaiter().GetResult(); }
                    catch (Exception) when (finishing.IsFaulted) { }
                }
            }
        }
    }

    private void ConvertPictures(long fieldInterval)
    {
        while (!stopped)
        {
            feed.WaitForInput(TimeSpan.FromMilliseconds(35));
            if (!stopped)
                feed.ConvertLatest(10, fieldInterval, displayAspectRatio: 4d / 3);
        }
    }

    private unsafe void OfferPicture(TestSignalGenerator signal)
    {
        var bytes = signal.VideoBytes;
        // Offer copies the generator's reusable raw buffer before this pin expires.
        fixed (byte* data = bytes)
            feed.Offer((IntPtr)data, TestSignalGenerator.Width, TestSignalGenerator.Height,
                TestSignalGenerator.RowBytes, (ulong)bytes.Length, signal.NoInput,
                CapturePixelFormat.V210, TestSignalGenerator.FieldDominance, signal.FrameIndex);
    }
}
