namespace CaptureRack.Recording;

// Both tracks share the first packet's origin. Each track keeps its own correction
// after an input timestamp repeats or rolls back.
internal sealed class EncodedPacketTimeline
{
    private long? origin;
    private long previousVideo = -1, previousAudio = -1;
    private long videoEnd, audioEnd, videoOffset, audioOffset;

    internal (long Start, long End) ClipTime(bool video, long time, long duration, long timeScale)
    {
        var timestamp = (long)((decimal)time * TimeSpan.TicksPerSecond / timeScale);
        var ticks = (long)((decimal)duration * TimeSpan.TicksPerSecond / timeScale);
        origin ??= timestamp;
        ref var previous = ref (video ? ref previousVideo : ref previousAudio);
        ref var end = ref (video ? ref videoEnd : ref audioEnd);
        ref var offset = ref (video ? ref videoOffset : ref audioOffset);
        var start = Math.Max(0, timestamp - origin.Value + offset);
        if (start <= previous)
        {
            offset += end - start;
            start = end;
        }
        previous = start;
        end = start + ticks;
        return (start, end);
    }
}
