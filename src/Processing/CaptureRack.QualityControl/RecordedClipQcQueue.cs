namespace CaptureRack.QualityControl;

/// <summary>Serializes recorded clip checks and reserves their report paths until each check finishes.</summary>
public sealed class RecordedClipQcQueue
{
    private readonly Lock sync = new();
    private readonly List<string> paths = [];
    private Task tail = Task.CompletedTask;
    public int Count { get { lock (sync) return paths.Count; } }
    public Task Completion { get { lock (sync) return tail; } }

    public Task Enqueue(string path, Func<Task> check) => Schedule(path, check, ConfigureAwaitOptions.ContinueOnCapturedContext);

    /// <summary>Runs independently of the caller's dispatcher, including during synchronous desktop shutdown.</summary>
    public Task EnqueueOnWorker(string path, Func<Task> check) => Schedule(path, check, ConfigureAwaitOptions.None);

    private Task Schedule(string path, Func<Task> check, ConfigureAwaitOptions context)
    {
        var published = Path.GetFullPath(path);
        lock (sync)
        {
            paths.Add(published);
            return tail = CheckAfterAsync(tail, published, check, context);
        }
    }

    private async Task CheckAfterAsync(Task previous, string path, Func<Task> check, ConfigureAwaitOptions context)
    {
        await previous.ConfigureAwait(context | ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);
        try { await check(); }
        finally { lock (sync) paths.Remove(path); }
    }

    public async Task<bool> UsesReportPathsAsync(string path) =>
        await MatchReportPathAsync(path) != QcRecordingPathMatch.Independent;

    public async Task<QcRecordingPathMatch> MatchReportPathAsync(string path)
    {
        string[] reserved;
        lock (sync) reserved = [.. paths];
        var pending = QcRecordingPathMatch.Independent;
        foreach (var clip in reserved)
        {
            var match = await QcRecordingPaths.CompareAsync(path, clip, clip);
            if (match == QcRecordingPathMatch.Independent) continue;
            lock (sync)
            {
                if (!paths.Contains(clip)) continue;
            }
            if (match == QcRecordingPathMatch.PublishedMedia) return match;
            pending = match;
        }
        return pending;
    }
}
