namespace CaptureRack.Monitoring.Rf;

/// <summary>Tracks one file selection and load on the owning desktop dispatcher.</summary>
public sealed class RfFileOpenRequest
{
    public bool IsOpening { get; private set; }
    public string? CandidatePath { get; private set; }

    public async Task RunAsync(Func<Task<string?>> choose, Func<string, Task> load,
        Action refresh, Action<Exception> reportError)
    {
        if (IsOpening) return;
        IsOpening = true;
        try
        {
            refresh();
            CandidatePath = await choose();
            if (CandidatePath is { } path) await load(path);
        }
        catch (Exception ex) { reportError(ex); }
        finally
        {
            CandidatePath = null;
            IsOpening = false;
            refresh();
        }
    }
}
