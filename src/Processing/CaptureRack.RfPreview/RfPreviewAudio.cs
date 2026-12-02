using CaptureRack.Audio;

namespace CaptureRack.App;

internal sealed record RfAudioReading(long Generation, string? Track, bool Locked, StereoLevels? Levels)
{
    internal string? MeterStatus(string waiting) =>
        Locked ? Track : string.IsNullOrEmpty(Track) ? waiting : $"{Track} · {waiting}";
}

// One sink per preview selection. Track tokens prevent delayed PCM or lock events
// from the preceding track (including a reacquisition of the same name).
internal sealed class RfPreviewAudio(string? initialTrack = null)
{
    private readonly Lock gate = new();
    private long generation;
    private string? track = initialTrack;
    private StereoMonitor? monitor;
    private bool locked;
    private StereoMonitor.AudioWindow? pendingWindow;
    private long pendingWindowGeneration;
    private bool analyzingSpectrum;
    private long spectrumGeneration = -1;
    private IReadOnlyList<float>? cachedSpectrum;

    public long SelectTrack(string name, int channels, uint sampleRate)
    {
        if (channels is < 1 or > 2 || sampleRate == 0) throw new ArgumentOutOfRangeException();
        lock (gate)
        {
            track = name;
            monitor = new StereoMonitor(CaptureAudioFormat.Pcm16, sampleRate, channels: channels);
            locked = false;
            pendingWindow = null;
            cachedSpectrum = null;
            spectrumGeneration = -1;
            return ++generation;
        }
    }

    public void LoseLock(long token)
    {
        lock (gate)
        {
            if (generation != token) return;
            generation++;
            monitor = null;
            locked = false;
            pendingWindow = null;
            cachedSpectrum = null;
            spectrumGeneration = -1;
        }
    }

    public void SubmitPcm(long token, ReadOnlySpan<short> pcm)
    {
        lock (gate)
        {
            if (generation != token || monitor is null || pcm.IsEmpty) return;
            if (pcm.Length % monitor.Channels != 0) throw new ArgumentException("Incomplete PCM frame.", nameof(pcm));
            for (int i = 0; i < pcm.Length; i += monitor.Channels)
                monitor.AddFrame(pcm.Slice(i, monitor.Channels));
            locked = true;
        }
    }

    public RfAudioReading Read(bool spectrum = false)
    {
        StereoMonitor.AudioWindow? window;
        RfAudioReading reading;
        lock (gate)
        {
            window = spectrum ? monitor?.Read() : null;
            reading = new(generation, track, locked, window?.Level ?? monitor?.ReadMeterLevels());
        }
        return window is null ? reading : reading with { Levels = window.Analyze() };
    }

    // Non-blocking read for the 60 Hz UI clock: returns fresh meter peaks immediately
    // while coalescing PCM spectrum FFT onto a single background worker.
    public RfAudioReading ReadForDisplay(bool spectrum = false)
    {
        bool startAnalyzer = false;
        RfAudioReading reading;
        lock (gate)
        {
            StereoMonitor.AudioWindow? window = spectrum ? monitor?.Read() : null;
            var levels = window?.Level ?? monitor?.ReadMeterLevels();
            if (window is not null)
            {
                pendingWindow = window;
                pendingWindowGeneration = generation;
                if (!analyzingSpectrum)
                {
                    analyzingSpectrum = true;
                    startAnalyzer = true;
                }
            }
            if (spectrum && levels is not null && spectrumGeneration == generation && cachedSpectrum is { } bins)
                levels = levels with { Spectrum = bins };
            reading = new(generation, track, locked, levels);
        }

        if (startAnalyzer)
            _ = Task.Run(AnalyzeSpectrumLoop);
        return reading;
    }

    private void AnalyzeSpectrumLoop()
    {
        while (true)
        {
            StereoMonitor.AudioWindow work;
            long workGen;
            lock (gate)
            {
                if (pendingWindow is not { } next)
                {
                    analyzingSpectrum = false;
                    return;
                }
                work = next;
                workGen = pendingWindowGeneration;
                pendingWindow = null;
            }

            var analyzed = work.Analyze();
            lock (gate)
            {
                if (workGen == generation)
                {
                    spectrumGeneration = workGen;
                    cachedSpectrum = analyzed.Spectrum;
                }
            }
        }
    }
}
