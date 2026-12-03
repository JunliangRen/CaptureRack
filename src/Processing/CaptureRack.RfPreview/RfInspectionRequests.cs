namespace CaptureRack.App;

// Begin, cancel and dispose on the owning workspace dispatcher. Workers only observe Token.
internal sealed class RfInspectionRequests
{
    private Request? current;
    internal bool IsPending => current?.IsCurrent == true;

    internal Request Begin(CancellationToken lifetime = default)
    {
        var previous = current;
        var next = new Request(this, lifetime);
        current = next;
        previous?.Cancel();
        return next;
    }

    internal void Cancel()
    {
        var previous = current;
        current = null;
        previous?.Cancel();
    }

    internal sealed class Request(RfInspectionRequests owner, CancellationToken lifetime) : IDisposable
    {
        private readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        internal CancellationToken Token => stop.Token;
        internal bool IsCurrent => owner.current == this && !stop.IsCancellationRequested;
        internal void Cancel() => stop.Cancel();

        public void Dispose()
        {
            if (owner.current == this) owner.current = null;
            stop.Dispose();
        }
    }
}
