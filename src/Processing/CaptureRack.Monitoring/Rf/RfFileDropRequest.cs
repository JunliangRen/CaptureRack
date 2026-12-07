using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Rf;

/// <summary>Resolves a desktop drop on the UI context that owns the RF playback session.</summary>
public sealed class RfFileDropRequest(Func<bool> canAccept, Func<string, Task> open, Action<Exception> failed)
{
    private long latest;

    public bool CanAccept => canAccept();

    public async Task ReadAsync(Func<Task<IEnumerable<string>>> readPaths)
    {
        if (!CanAccept) return;
        long request = ++latest;
        try
        {
            var paths = await readPaths();
            if (request != latest || !CanAccept) return;
            string? path = paths.FirstOrDefault(item =>
                RfPlaybackFile.Extensions.Contains(Path.GetExtension(item), StringComparer.OrdinalIgnoreCase));
            if (path != null) await open(path);
        }
        catch (Exception ex)
        {
            if (request == latest && CanAccept) failed(ex);
        }
    }
}
