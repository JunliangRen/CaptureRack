using System.Text.Json.Serialization;

namespace CaptureRack.Core;

public readonly record struct VideoSequenceStats(
    [property: JsonPropertyName("numberedFrames")] long NumberedFrames,
    [property: JsonPropertyName("comparableIntervals")] long ComparableIntervals,
    [property: JsonPropertyName("missingFrames")] long? MissingFrames,
    [property: JsonPropertyName("repeatedNumbers")] long RepeatedNumbers,
    [property: JsonPropertyName("backwardJumps")] long BackwardJumps);

/// <summary>Counts observed gaps between source frame numbers within one preview session or recording.</summary>
public sealed class VideoSequenceCounter
{
    private readonly Lock gate = new();
    private uint? previous;
    private long numbered, comparable, missing, repeated, backward;

    public void Observe(uint? sequence)
    {
        lock (gate)
        {
            uint? prior = previous;
            previous = sequence;
            if (!sequence.HasValue) return;
            numbered++;
            if (!prior.HasValue) return;

            uint advance = unchecked(sequence.Value - prior.Value);
            if (advance == 0) repeated++;
            else if (advance > int.MaxValue)
            {
                // A reset or late frame breaks continuity. Start again at the next delivered frame.
                backward++;
                previous = null;
            }
            else
            {
                comparable++;
                missing += advance - 1;
            }
        }
    }

    public VideoSequenceStats? Snapshot()
    {
        lock (gate)
            return numbered == 0 ? null : new(numbered, comparable, comparable == 0 ? null : missing, repeated, backward);
    }
}
