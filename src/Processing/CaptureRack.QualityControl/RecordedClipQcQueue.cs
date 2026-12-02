namespace CaptureRack.QualityControl;

/// <summary>Owned by the workspace command context. Reserves each published clip's reports
/// from enqueue through completion, including while an earlier clip is being checked.</summary>
public sealed class RecordedClipQcQueue
{
    private readonly List<string> paths = [];
    public int Count => paths.Count;
    public Task Completion { get; private set; } = Task.CompletedTask;

    public Task Enqueue(string path, Func<Task> check)
    {
        var published = Path.GetFullPath(path);
        paths.Add(published);
        return Completion = CheckAfterAsync(Completion, published, check);
    }

    private async Task CheckAfterAsync(Task previous, string path, Func<Task> check)
    {
        // Publish the reservation and tail before invoking any user code.
        await Task.Yield();
        await previous.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        try { await check(); }
        finally { paths.Remove(path); }
    }

    public async Task<bool> UsesReportPathsAsync(string path)
    {
        foreach (var clip in paths.ToArray())
        {
            var match = await QcRecordingPaths.CompareAsync(path, clip, clip);
            if (match != QcRecordingPathMatch.Independent)
                return true;
        }
        return false;
    }
}
