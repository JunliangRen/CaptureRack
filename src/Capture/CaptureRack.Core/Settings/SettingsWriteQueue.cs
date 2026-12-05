namespace CaptureRack.Core.Settings;

// Writers run serially off the UI thread. A newer snapshot replaces any snapshot still waiting to write.
public sealed class SettingsWriteQueue<T>(Action<T> save, Action<Exception?> report) where T : class
{
    private readonly Lock gate = new();
    private Task tail = Task.CompletedTask;
    private T? pending;
    private bool lastWriteFailed;

    public void Enqueue(T snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (gate)
        {
            if (pending is null)
                tail = tail.ContinueWith(_ => WritePending(), TaskScheduler.Default);
            pending = snapshot;
        }
    }

    // The owner can supersede pending edits with a synchronous final snapshot after awaiting this task.
    public Task DrainAsync(bool discardPending = false)
    {
        lock (gate)
        {
            if (discardPending)
                pending = null;
            return tail;
        }
    }

    private void WritePending()
    {
        T? snapshot;
        lock (gate)
        {
            snapshot = pending;
            pending = null;
        }
        if (snapshot is null) return;
        try
        {
            save(snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lastWriteFailed = true;
            report(ex);
            return;
        }
        if (lastWriteFailed)
        {
            lastWriteFailed = false;
            report(null);
        }
    }
}
