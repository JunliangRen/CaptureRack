using System.Threading.Channels;

namespace CaptureRack.Audio;

public sealed record PlaybackDevice(string Id, string Name);

public enum SpeakerPlaybackState { Off, Connecting, Playing, Unavailable }

/// <summary>Enumerate endpoints off the UI thread. Render owns the endpoint on a dedicated worker.
/// The empty ID follows the system default. Return when that default changes, or throw on disconnect.</summary>
public interface ISpeakerBackend
{
    IReadOnlyList<PlaybackDevice> ListDevices();
    void Render(SpeakerPlaybackSession session, string deviceId, int sampleRate, CancellationToken cancellation);
}

public sealed class SpeakerPlaybackSession
{
    internal SpeakerPlaybackSession() { }

    private sealed record Packet(byte[] Data, TimeSpan? End);
    private readonly Channel<Packet> packets = Channel.CreateBounded<Packet>(
        new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private Packet? pending;
    private int offset;
    internal long PlayedTicks = long.MinValue;
    private volatile SpeakerPlaybackState state = SpeakerPlaybackState.Connecting;
    internal SpeakerPlaybackState State => state;
    internal void MarkUnavailable() => state = SpeakerPlaybackState.Unavailable;
    public void MarkPlaying() => state = SpeakerPlaybackState.Playing;

    internal void Submit(byte[] data, TimeSpan? end)
    {
        if (state != SpeakerPlaybackState.Unavailable && data.Length >= 4 && data.Length % 4 == 0) packets.Writer.TryWrite(new(data, end));
    }

    // One render thread consumes whole stereo frames, retaining an unfinished packet.
    public bool Take(int capacity, out ArraySegment<byte> bytes, out TimeSpan? end, out int trailingFrames)
    {
        bytes = default;
        end = null;
        trailingFrames = 0;
        if (capacity <= 0 || (pending is null && !packets.Reader.TryRead(out pending))) return false;
        int remaining = (pending.Data.Length - offset) / 4;
        int frames = Math.Min(capacity, remaining);
        bytes = new(pending.Data, offset, frames * 4);
        end = pending.End;
        trailingFrames = remaining - frames;
        offset += bytes.Count;
        if (trailingFrames == 0)
        {
            pending = null;
            offset = 0;
        }
        return true;
    }
}
