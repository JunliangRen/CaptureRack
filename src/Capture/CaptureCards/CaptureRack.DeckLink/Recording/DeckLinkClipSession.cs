using CaptureRack.QualityControl;

namespace CaptureRack.DeckLink;

/// <summary>Owns the clip attached to one input. Issue commands from the host's serial UI context.</summary>
public sealed class DeckLinkClipSession
{
    private DeckLinkClip? clip;
    private TaskCompletionSource? transition;
    public bool IsRecording => clip != null;
    public bool IsTransitioning => transition != null;
    public Task WhenIdle => transition?.Task ?? Task.CompletedTask;

    public Task StartAsync(Func<Task<DeckLinkClip>> open, Action<DeckLinkClip>? opened = null)
    {
        if (IsTransitioning || IsRecording) return WhenIdle;
        return RunAsync(async () =>
        {
            clip = await open();
            opened?.Invoke(clip);
        });
    }

    public Task FinishAsync(string? error, Action stopping, Func<string, QcCaptureLog, Task> publish)
    {
        if (IsTransitioning || clip is not { } recording) return WhenIdle;
        return RunAsync(async () =>
        {
            var stopped = DateTimeOffset.UtcNow;
            stopping();
            try
            {
                var (path, log) = await Task.Run(() => recording.Finish(stopped, error));
                await publish(path, log);
            }
            finally { clip = null; }
        });
    }

    public async Task DrainAsync(Func<Task> finish)
    {
        await WhenIdle;
        if (IsRecording) await finish();
    }

    private async Task RunAsync(Func<Task> command)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transition = done;
        try { await command(); }
        finally
        {
            transition = null;
            // A close waiting for cleanup must continue even when the command reports an error to its caller.
            done.SetResult();
        }
    }
}
