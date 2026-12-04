using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace CaptureRack.Audio;

public interface IPreviewSpeaker : IDisposable
{
    bool Enabled { get; }
    TimeSpan? PlayedMediaTime { get; }
    void SubmitPcm16(ReadOnlySpan<short> samples, TimeSpan? mediaEnd = null);
}

/// <summary>Converts monitoring PCM into an owned, bounded stereo queue. Each endpoint attempt owns a fresh queue.</summary>
public sealed class SpeakerMonitor : IPreviewSpeaker
{
    private const double MuteThreshold = 0.0001;
    private readonly ISpeakerBackend backend;
    private readonly int sampleRate;
    private readonly Lock gate = new();
    private readonly AutoResetEvent changed = new(false);
    private readonly Thread worker;
    private volatile SpeakerPlaybackSession? active;
    private string deviceId = "";
    private CancellationTokenSource? rendering;
    private Task cancellationCallbacks = Task.CompletedTask;
    private bool disposed;
    private double volume = 0.8;

    public SpeakerMonitor(ISpeakerBackend backend, int sampleRate = 48000)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        this.backend = backend;
        this.sampleRate = sampleRate;
        worker = new Thread(Run) { IsBackground = true, Name = "CaptureRack speaker monitor" };
        worker.Start();
    }

    public static string StatusLabel(bool enabled, double gain, SpeakerPlaybackState state) =>
        !enabled || !(gain > MuteThreshold) ? "SpeakerMuted" : state switch
        {
            SpeakerPlaybackState.Playing => "SpeakerPlaying",
            SpeakerPlaybackState.Connecting => "SpeakerConnecting",
            SpeakerPlaybackState.Unavailable => "SpeakerUnavailable",
            _ => "WaitingPreview"
        };

    public SpeakerPlaybackState State => active?.State ?? SpeakerPlaybackState.Off;
    public TimeSpan? PlayedMediaTime
    {
        get
        {
            var session = active;
            long ticks = session is null ? long.MinValue : Volatile.Read(ref session.PlayedTicks);
            return ticks == long.MinValue ? null : TimeSpan.FromTicks(ticks);
        }
    }

    public bool Enabled
    {
        get => active != null;
        set
        {
            lock (gate)
            {
                if (disposed || Enabled == value) return;
                ReplaceSession(value);
            }
        }
    }

    public string DeviceId
    {
        get { lock (gate) return deviceId; }
        set
        {
            lock (gate)
            {
                if (disposed || deviceId == (value ?? "")) return;
                deviceId = value ?? "";
                if (Enabled) ReplaceSession(true);
            }
        }
    }

    public double Volume
    {
        get => Volatile.Read(ref volume);
        set
        {
            var gain = double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);
            lock (gate)
            {
                var mute = volume > MuteThreshold && gain <= MuteThreshold;
                Volatile.Write(ref volume, gain);
                if (mute && Enabled && !disposed) ReplaceSession(true);
            }
        }
    }

    /// <summary>Discard queued audio and render state when changing tracks or routing.</summary>
    public void Reset()
    {
        lock (gate)
        {
            if (!disposed && Enabled) ReplaceSession(true);
        }
    }

    private void ReplaceSession(bool enable)
    {
        active = enable ? new SpeakerPlaybackSession() : null;
        if (rendering is { IsCancellationRequested: false })
            cancellationCallbacks = rendering.CancelAsync();
        changed.Set();
    }

    internal void Submit(byte[] stereoPcm16, TimeSpan? mediaEnd) => active?.Submit(stereoPcm16, mediaEnd);

    private void Run()
    {
        try
        {
            while (true)
            {
                SpeakerPlaybackSession? session;
                CancellationTokenSource? attempt;
                string id;
                lock (gate)
                {
                    if (disposed) return;
                    session = active;
                    id = deviceId;
                    attempt = rendering = session is null ? null : new CancellationTokenSource();
                    // Any earlier wake-up is represented by the session and endpoint we just read.
                    changed.Reset();
                }
                if (session == null)
                {
                    changed.WaitOne();
                    continue;
                }
                using var completedAttempt = attempt!;
                bool unavailable = false;
                try { backend.Render(session, id, sampleRate, completedAttempt.Token); }
                catch (OperationCanceledException) when (completedAttempt.IsCancellationRequested) { }
                // An optional speaker backend must not take down an active capture on its worker thread.
                catch (Exception ex) when (ex is not OutOfMemoryException and not AccessViolationException)
                {
                    unavailable = true;
                    Trace.TraceWarning("Speaker output: {0}", ex.Message);
                }
                Task callbacks;
                lock (gate)
                {
                    rendering = null;
                    callbacks = cancellationCallbacks;
                    cancellationCallbacks = Task.CompletedTask;
                    if (active == session)
                    {
                        var next = new SpeakerPlaybackSession();
                        if (unavailable) next.MarkUnavailable();
                        active = next;
                    }
                }
                try { callbacks.GetAwaiter().GetResult(); }
                catch (Exception ex)
                {
                    // A native cancellation hook belongs to the retired endpoint only.
                    Trace.TraceWarning("Closing speaker output: {0}", ex.Message);
                }
                if (unavailable) changed.WaitOne(500);
            }
        }
        finally
        {
            lock (gate) changed.Dispose();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            ReplaceSession(false);
        }
        worker.Join(250);
    }

    public void SubmitPcm16(ReadOnlySpan<short> samples, TimeSpan? mediaEnd = null)
    {
        var session = active;
        if (session is null || session.State == SpeakerPlaybackState.Unavailable || samples.IsEmpty)
            return;

        SubmitStereo16(session, samples, mediaEnd);
    }

    private void SubmitStereo16(SpeakerPlaybackSession session, ReadOnlySpan<short> samples, TimeSpan? mediaEnd)
    {
        var gain = Volume;
        if (gain <= MuteThreshold) return;
        var bytes = new byte[samples.Length * 2];
        var dest = MemoryMarshal.Cast<byte, short>(bytes);

        for (var i = 0; i < samples.Length; i++)
            dest[i] = (short)Math.Clamp((int)Math.Round(samples[i] * gain), short.MinValue, short.MaxValue);
        session.Submit(bytes, mediaEnd);
    }

    private void SubmitStereo32(SpeakerPlaybackSession session, ReadOnlySpan<int> samples)
    {
        var gain = Volume;
        if (gain <= MuteThreshold)
            return;

        var bytes = new byte[samples.Length * 2];
        var dest = MemoryMarshal.Cast<byte, short>(bytes);
        for (var i = 0; i < samples.Length; i++)
        {
            var high16 = samples[i] >> 16;
            dest[i] = (short)Math.Clamp((int)Math.Round(high16 * gain), short.MinValue, short.MaxValue);
        }
        session.Submit(bytes, null);
    }

    public void SubmitInterleavedPcm16(ReadOnlySpan<short> samples, int channels, AudioMonitorRoute route,
        AudioChannelLayout layout = AudioChannelLayout.Unknown, int activePairMask = 1)
    {
        var session = active;
        if (session is null || session.State == SpeakerPlaybackState.Unavailable || samples.IsEmpty || channels <= 0)
            return;
        if (channels == 2)
        {
            SubmitStereo16(session, samples, null);
            return;
        }

        SubmitRouted(session, samples, channels, route, layout, activePairMask, 32768.0);
    }

    public void SubmitInterleavedPcm32(ReadOnlySpan<int> samples, int channels, AudioMonitorRoute route,
        AudioChannelLayout layout = AudioChannelLayout.Unknown, int activePairMask = 1)
    {
        var session = active;
        if (session is null || session.State == SpeakerPlaybackState.Unavailable || samples.IsEmpty || channels <= 0)
            return;
        if (channels == 2)
        {
            SubmitStereo32(session, samples);
            return;
        }

        SubmitRouted(session, samples, channels, route, layout, activePairMask, 2147483648.0);
    }

    private void SubmitRouted<T>(SpeakerPlaybackSession session, ReadOnlySpan<T> samples, int channels,
        AudioMonitorRoute route, AudioChannelLayout layout, int activePairMask, double fullScale)
        where T : INumberBase<T>
    {
        var gain = Volume;
        if (gain <= MuteThreshold)
            return;

        var frameCount = samples.Length / channels;
        if (frameCount <= 0)
            return;

        var safeChannels = Math.Min(channels, AudioMonitorRoute.MaxSupportedChannels);
        var bytes = new byte[frameCount * 4];
        var dest = MemoryMarshal.Cast<byte, short>(bytes);
        Span<double> frame = stackalloc double[safeChannels];
        var scale = 32767.0 * gain;
        for (var f = 0; f < frameCount; f++)
        {
            var baseOffset = f * channels;
            for (var ch = 0; ch < safeChannels; ch++)
                frame[ch] = double.CreateChecked(samples[baseOffset + ch]) / fullScale;
            var (l, r) = AudioMonitorMixer.RouteFrame(frame, route, layout, activePairMask);
            dest[f * 2] = (short)Math.Clamp((int)Math.Round(l * scale), short.MinValue, short.MaxValue);
            dest[f * 2 + 1] = (short)Math.Clamp((int)Math.Round(r * scale), short.MinValue, short.MaxValue);
        }
        session.Submit(bytes, null);
    }
}
