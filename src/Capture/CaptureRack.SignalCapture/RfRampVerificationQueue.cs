namespace CaptureRack.SignalCapture;

/// <summary>Serializes offline ramp checks across receiver sessions in one workspace.</summary>
public sealed class RfRampVerificationQueue
{
    private readonly Lock gate = new();
    private Task idle = Task.CompletedTask;

    public Task Completion { get { lock (gate) return idle; } }

    internal (Task Previous, Task Result) Enqueue(Func<Task> verify)
    {
        lock (gate)
        {
            var previous = idle;
            var result = VerifyAfterAsync(previous, verify);
            idle = ObserveAsync(result);
            return (previous, result);
        }
    }

    private static async Task VerifyAfterAsync(Task previous, Func<Task> verify)
    {
        // File reads and decoding must also start off the dispatcher when the queue is empty.
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        await verify().ConfigureAwait(false);
    }

    private static async Task ObserveAsync(Task result) =>
        await result.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
}

// Capture is complete before this work is queued. A publication error can follow a successful sample check.
internal sealed class RfRampCheck
{
    internal RfRampCheck(RfRampVerificationQueue queue, RfRampQc file, Func<RfRampQc, Task>? verify = null)
    {
        File = file;
        (Previous, Result) = queue.Enqueue(async () =>
        {
            if (verify == null) file.VerifyAndPublish(count => VerifiedSamples = count);
            else
            {
                await verify(file).ConfigureAwait(false);
                VerifiedSamples = file.FileSamples;
            }
        });
    }

    internal RfRampQc File { get; }
    internal Task Previous { get; }
    internal Task Result { get; }
    internal long? VerifiedSamples { get; private set; }
}
