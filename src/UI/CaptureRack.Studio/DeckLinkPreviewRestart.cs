namespace CaptureRack.Studio;

/// <summary>Dispatcher-owned. The current preview must release its input before a scan or the next open.</summary>
internal sealed class DeckLinkPreviewRestart
{
    private enum Phase { Idle, Releasing, Scanning, Ready }
    private Phase phase;
    private int generation;
    private Func<Task>? pendingScan;

    internal bool Pending => phase != Phase.Idle;

    internal bool Request(Func<Task>? scan = null)
    {
        if (Pending) return false;
        pendingScan = scan;
        phase = Phase.Releasing;
        return true;
    }

    internal async Task AfterReleaseAsync()
    {
        if (phase != Phase.Releasing) return;
        if (pendingScan is { } scan)
        {
            pendingScan = null;
            phase = Phase.Scanning;
            int current = generation;
            try { await scan(); }
            catch
            {
                if (current == generation) Cancel();
                throw;
            }
            if (current != generation) return;
        }
        phase = Phase.Ready;
    }

    internal bool Take()
    {
        if (phase != Phase.Ready) return false;
        phase = Phase.Idle;
        return true;
    }

    internal void Cancel()
    {
        generation++;
        pendingScan = null;
        phase = Phase.Idle;
    }
}
