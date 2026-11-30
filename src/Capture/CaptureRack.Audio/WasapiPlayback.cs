using System.Runtime.Versioning;

namespace CaptureRack.Audio;

[SupportedOSPlatform("windows")]
public sealed class WasapiPlayback : IDisposable
{
    private readonly Lock selectionGate = new();
    internal SpeakerMonitor Monitor { get; }

    public WasapiPlayback(uint sampleRate) : this(sampleRate, new WasapiSpeakerBackend())
    {
        PlaybackDevices.SelectionChanged += FollowSelection;
        FollowSelection();
    }

    internal WasapiPlayback(uint sampleRate, ISpeakerBackend backend) =>
        Monitor = new SpeakerMonitor(backend, checked((int)sampleRate));

    private void FollowSelection()
    {
        lock (selectionGate) Monitor.DeviceId = PlaybackDevices.SelectedId;
    }

    public bool Enabled { get => Monitor.Enabled; set => Monitor.Enabled = value; }
    public TimeSpan? PlayedMediaTime => Monitor.PlayedMediaTime;
    public void Submit(byte[] stereoPcm16, TimeSpan? mediaEnd) => Monitor.Submit(stereoPcm16, mediaEnd);

    public void Dispose()
    {
        PlaybackDevices.SelectionChanged -= FollowSelection;
        Monitor.Dispose();
    }

    internal sealed class MediaTimeline(int rate)
    {
        private readonly Queue<(long Start, long End, long MediaEnd)> anchors = new();

        internal void Add(long start, int frames, long endTicks, int trailingFrames) =>
            anchors.Enqueue((start, start + frames, MediaTicksAt(endTicks, trailingFrames, rate)));

        internal long Read(bool valid, long played)
        {
            if (!valid) return long.MinValue;
            while (anchors.TryPeek(out var old) && old.End <= played) anchors.Dequeue();
            return anchors.TryPeek(out var anchor) && played >= anchor.Start
                ? MediaTicksAt(anchor.MediaEnd, anchor.End - played, rate) : long.MinValue;
        }
    }

    internal static long MediaTicksAt(long endTicks, long remainingFrames, int sampleRate) =>
        endTicks - remainingFrames * TimeSpan.TicksPerSecond / sampleRate;
}
