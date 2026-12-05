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
