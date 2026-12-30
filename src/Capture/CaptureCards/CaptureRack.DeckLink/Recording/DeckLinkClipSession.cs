using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;

namespace CaptureRack.DeckLink;

/// <summary>Owns the clip attached to one input. Issue commands from the host's serial UI context.</summary>
public sealed class DeckLinkClipSession
{
    private readonly RecordingSession<DeckLinkClip> session = new();
    public DeckLinkClip? Active => session.Active;
    public bool IsRecording => Active != null;
    public bool IsTransitioning => session.IsTransitioning;
    public Task WhenIdle => session.WhenIdle;

    public Task StartAsync(Func<Task<DeckLinkClip>> open, Action<DeckLinkClip>? opened = null) =>
        session.StartAsync(open, opened);

    public Task FinishAsync(string? error, Action stopping, Func<string, QcCaptureLog, Task> publish)
    {
        var stopped = DateTimeOffset.UtcNow;
        return session.FinishAsync(async recording =>
        {
            var (path, log) = await Task.Run(() => recording.Finish(stopped, error));
            await publish(path, log);
        }, stopping);
    }

    public Task DrainAsync(Func<Task> finish) => session.DrainAsync(finish);
}
