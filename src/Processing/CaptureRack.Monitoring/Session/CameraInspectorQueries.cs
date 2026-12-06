namespace CaptureRack.Monitoring.Session;

// Begin, cancel and release on the inspector's owning context. Only the device work runs on workers.
public sealed class CameraInspectorQueries : IDisposable
{
    private CancellationTokenSource? active;
    private bool disposed;
    public bool IsBusy => active != null;

    public async Task RunAsync(Func<CancellationToken, Task> read, Action finished, bool replace = false)
    {
        if (disposed || (IsBusy && !replace)) return;
        using var next = new CancellationTokenSource();
        var previous = active;
        active = next;
        try
        {
            previous?.Cancel();
            next.Token.ThrowIfCancellationRequested();
            await read(next.Token);
        }
        catch (OperationCanceledException) when (next.IsCancellationRequested) { }
        finally
        {
            if (active == next)
            {
                active = null;
                finished();
            }
        }
    }

    public void Cancel() => active?.Cancel();

    public void Dispose()
    {
        disposed = true;
        var previous = active;
        active = null;
        previous?.Cancel();
    }
}
