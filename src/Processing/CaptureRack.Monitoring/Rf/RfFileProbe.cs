using CaptureRack.Core;
using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Rf;

/// <summary>Probes one candidate at a time. Open and close are issued by the workspace dispatcher.</summary>
public sealed class RfFileProbe
{
    private readonly Func<string, string?> findTool;
    private readonly CancellationTokenSource lifetime = new();
    private Task pending = Task.CompletedTask;
    private Task? closing;

    public RfFileProbe() : this(FfmpegTools.FindTool) { }
    internal RfFileProbe(Func<string, string?> findTool) => this.findTool = findTool;

    public Task<(RfPlaybackFile File, string? Ffmpeg)> OpenAsync(string path)
    {
        ObjectDisposedException.ThrowIf(closing != null, this);
        if (!pending.IsCompleted) throw new InvalidOperationException("An RF file probe is already running.");
        var token = lifetime.Token;
        var worker = Task.Run(() =>
        {
            bool compressed = Path.GetExtension(path).ToLowerInvariant() is ".flac" or ".ldf";
            var file = RfPlaybackFile.Open(path, compressed ? findTool("ffprobe") : null, token);
            string? ffmpeg = compressed ? findTool("ffmpeg") : null;
            token.ThrowIfCancellationRequested();
            return (file, ffmpeg);
        }, token);
        pending = worker;
        return worker;
    }

    public Task Completion => closing ?? pending;

    public Task CloseAsync() => closing ??= DrainAsync();

    private async Task DrainAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        // The caller of OpenAsync receives the probe error. Shutdown only waits for the worker.
        await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lifetime.Dispose();
    }
}
