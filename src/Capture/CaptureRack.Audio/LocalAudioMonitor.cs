using System.Runtime.Versioning;

namespace CaptureRack.Audio;

[SupportedOSPlatform("windows")]
public sealed class LocalAudioMonitor : IPreviewSpeaker
{
    private readonly WasapiPlayback playback;
    internal SpeakerMonitor Monitor => playback.Monitor;
    public SpeakerPlaybackState State => Monitor.State;
    public TimeSpan? PlayedMediaTime => playback.PlayedMediaTime;
    public bool Enabled { get => playback.Enabled; set => playback.Enabled = value; }
    public double Volume { get => playback.Monitor.Volume; set => playback.Monitor.Volume = value; }

    public LocalAudioMonitor(uint sampleRate = 48000) : this(new WasapiPlayback(sampleRate)) { }
    internal LocalAudioMonitor(WasapiPlayback playback) => this.playback = playback;

    public void SubmitPcm16(ReadOnlySpan<short> samples, TimeSpan? mediaEnd = null) =>
        playback.Monitor.SubmitPcm16(samples, mediaEnd);

    public void SubmitInterleavedPcm16(ReadOnlySpan<short> samples, int channels, AudioMonitorRoute route,
        AudioChannelLayout layout = AudioChannelLayout.Unknown, int activePairMask = 1) =>
        playback.Monitor.SubmitInterleavedPcm16(samples, channels, route, layout, activePairMask);

    public void SubmitInterleavedPcm32(ReadOnlySpan<int> samples, int channels, AudioMonitorRoute route,
        AudioChannelLayout layout = AudioChannelLayout.Unknown, int activePairMask = 1) =>
        playback.Monitor.SubmitInterleavedPcm32(samples, channels, route, layout, activePairMask);

    public void Dispose() => playback.Dispose();
}
