namespace CaptureRack.Monitoring.Session;

/// <summary>One clip per input. Issue commands and observe completion on the same serial UI context.</summary>
public sealed class RecordingSession<TClip> where TClip : class
{
    private TaskCompletionSource? transition;
    public TClip? Active { get; private set; }
    public bool IsTransitioning => transition != null;
    public bool IsFinishing { get; private set; }
    public Task WhenIdle => transition?.Task ?? Task.CompletedTask;

    public Task StartAsync(Func<Task<TClip>> open, Action<TClip>? opened = null)
    {
        if (IsTransitioning || Active != null) return WhenIdle;
        return RunAsync(async () =>
        {
            Active = await open();
            opened?.Invoke(Active);
        });
    }

    public Task FinishAsync(Func<TClip, Task> finish, Action? stopping = null)
    {
        if (IsTransitioning || Active is not { } current) return WhenIdle;
        return RunAsync(async () =>
        {
            IsFinishing = true;
            stopping?.Invoke();
            try { await finish(current); }
            finally { Active = null; }
        });
    }

    // A writer can complete on its own. A pending manual stop owns its result,
    // and a delayed notification must never detach the next clip.
    public bool TryReleaseCompleted(TClip clip)
    {
        if (IsFinishing || Active == null || !ReferenceEquals(Active, clip)) return false;
        Active = null;
        return true;
    }

    public async Task DrainAsync(Func<Task> finish)
    {
        await WhenIdle;
        if (Active != null) await finish();
    }

    private async Task RunAsync(Func<Task> command)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transition = done;
        try { await command(); }
        finally
        {
            IsFinishing = false;
            transition = null;
            // A close waiting for cleanup must continue even when the command reports an error to its caller.
            done.SetResult();
        }
    }
}
