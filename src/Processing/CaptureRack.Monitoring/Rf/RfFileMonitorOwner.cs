using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Rf;

/// <summary>Owns the selected file reader on the workspace dispatcher. Closing a reader also cancels pending opens.</summary>
public sealed class RfFileMonitorOwner
{
    private long selection;
    private bool closed;
    public RfFileMonitorSession? Current { get; private set; }
    public Task PendingRelease { get; private set; } = Task.CompletedTask;

    public Task ReleaseAsync()
    {
        selection++;
        if (Current is { } previous)
        {
            Current = null;
            PendingRelease = previous.DisposeAsync().AsTask();
        }
        return PendingRelease;
    }

    public Task CloseAsync()
    {
        closed = true;
        return ReleaseAsync();
    }

    public async Task<RfFileMonitorSession?> OpenAsync(RfPlaybackFile file, string? ffmpeg, bool renderSpectrum)
    {
        if (closed) return null;
        // A new open (even at the same path) or a rate edit has its own measurement epoch.
        if (Current is { } existing && ReferenceEquals(existing.File, file)) return existing;
        var released = ReleaseAsync();
        long requested = selection;
        await released;
        if (selection != requested) return null;
        return Current = new(file, ffmpeg)
        {
            MinimumSpectrumInterval = RfFftAnalyzer.DisplayInterval,
            RenderSpectrum = renderSpectrum
        };
    }
}
