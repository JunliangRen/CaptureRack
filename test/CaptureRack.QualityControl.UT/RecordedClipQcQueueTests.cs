using Xunit;

namespace CaptureRack.QualityControl.UT;

public sealed class RecordedClipQcQueueTests
{
    [Fact]
    public async Task SecondClipCanReserveReportsWhileFirstIsCheckingAndCloseDrainsBoth()
    {
        var queue = new RecordedClipQcQueue();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<int>();
        var first = queue.Enqueue("first.mov", async () => { await gate.Task; order.Add(1); });
        var second = queue.Enqueue("second.mov", () => { order.Add(2); return Task.CompletedTask; });
        Assert.Equal(2, queue.Count);
        Assert.True(await queue.UsesReportPathsAsync("second.mov"));
        Assert.True(await queue.UsesReportPathsAsync("first.mov"));
        Assert.False(second.IsCompleted);
        Assert.Same(second, queue.Completion);
        gate.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal([1, 2], order);
        Assert.Equal(0, queue.Count);
        Assert.False(await queue.UsesReportPathsAsync("first.mov"));
    }

    [Fact]
    public async Task FailedCheckReleasesItsReservationAndNextClipRuns()
    {
        var queue = new RecordedClipQcQueue();
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.Enqueue("failed.mov", () => failure.Task);
        bool checkedNext = false;
        var second = queue.Enqueue("valid.mov", () => { checkedNext = true; return Task.CompletedTask; });
        failure.SetException(new IOException("storage unavailable"));
        await Assert.ThrowsAsync<IOException>(() => first);
        await second.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(checkedNext);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public async Task WorkerChecksDrainWhileTheUiThreadIsBlockedAndRecoverFromCancellation()
    {
        var queue = new RecordedClipQcQueue();
        var ui = new TrackingContext();
        var token = TestContext.Current.CancellationToken;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.EnqueueOnWorker("cancelled.mov", async () =>
        {
            await start.Task;
            throw new OperationCanceledException();
        });
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(ui);
            var second = queue.EnqueueOnWorker("saved.mov", () =>
            {
                Assert.NotSame(ui, SynchronizationContext.Current);
                return Task.CompletedTask;
            });
            Assert.Equal(2, queue.Count);
            start.SetResult();
            // Exercise the synchronous Window.Closed fallback without pumping the initiating context.
            WaitForWindowClose(second, token);
            Assert.Equal(0, queue.Count);
            Assert.Equal(0, ui.Posts);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
            start.TrySetResult();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
    }

    private static void WaitForWindowClose(Task check, CancellationToken token) =>
        check.WaitAsync(TimeSpan.FromSeconds(10), token).GetAwaiter().GetResult();

    private sealed class TrackingContext : SynchronizationContext
    {
        internal int Posts;
        public override void Post(SendOrPostCallback callback, object? state)
        {
            Interlocked.Increment(ref Posts);
            base.Post(value =>
            {
                var previous = Current;
                try
                {
                    SetSynchronizationContext(this);
                    callback(value);
                }
                finally { SetSynchronizationContext(previous); }
            }, state);
        }
    }

    [Fact]
    public async Task NativeCheckPostsBackToItsOriginatingContext()
    {
        var context = new TrackingContext();
        var queue = new RecordedClipQcQueue();
        var previous = SynchronizationContext.Current;
        Task pending;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            pending = queue.Enqueue("native.mov", () =>
            {
                Assert.Same(context, SynchronizationContext.Current);
                return Task.CompletedTask;
            });
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        await pending.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(context.Posts > 0);
    }

    [Fact]
    public async Task ConcurrentPublicationsReserveAllPathsAndNeverOverlapChecks()
    {
        var queue = new RecordedClipQcQueue();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int running = 0, finished = 0;
        var tasks = new Task[32];
        try
        {
            Parallel.For(0, tasks.Length, i =>
                tasks[i] = queue.EnqueueOnWorker($"clip-{i}.mov", async () =>
                {
                    Assert.Equal(1, Interlocked.Increment(ref running));
                    await release.Task;
                    await Task.Yield();
                    Interlocked.Decrement(ref running);
                    Interlocked.Increment(ref finished);
                }));
            Assert.Equal(tasks.Length, queue.Count);
            foreach (var i in Enumerable.Range(0, tasks.Length))
                Assert.Equal(QcRecordingPathMatch.PublishedMedia, await queue.MatchReportPathAsync($"clip-{i}.mov"));
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(tasks).WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(tasks.Length, finished);
        Assert.True(queue.Completion.IsCompletedSuccessfully);
        Assert.Equal(0, queue.Count);
    }

    [Theory]
    [InlineData("capture.mov")]
    [InlineData("capture.ts")]
    [InlineData("capture.ts192")]
    [InlineData("capture.m2t")]
    [InlineData("capture.dv")]
    public async Task PublishedFileCanBeRecheckedWhenItsOwnReservationEnds(string file)
    {
        var queue = new RecordedClipQcQueue();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = queue.EnqueueOnWorker(file, () => release.Task);
        try
        {
            Assert.Equal(QcRecordingPathMatch.PublishedMedia, await queue.MatchReportPathAsync(file));
            Assert.False(await queue.UsesReportPathsAsync("another-" + file));
        }
        finally
        {
            release.TrySetResult();
            await check.WaitAsync(TestContext.Current.CancellationToken);
        }
        Assert.False(await queue.UsesReportPathsAsync(file));
    }

    [Fact]
    public async Task SiblingContainerCannotOverwriteQueuedRecordingReport()
    {
        var directory = Directory.CreateTempSubdirectory();
        var movie = Path.Combine(directory.FullName, "clip.mov");
        var sibling = Path.Combine(directory.FullName, "clip.mkv");
        File.WriteAllBytes(movie, []);
        File.WriteAllBytes(sibling, []);
        var queue = new RecordedClipQcQueue();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = queue.Enqueue(movie, () => release.Task);
        try
        {
            Assert.Equal(QcRecordingPathMatch.SharedReportNames, await queue.MatchReportPathAsync(sibling));
            Assert.Equal(QcRecordingPathMatch.PublishedMedia, await queue.MatchReportPathAsync(movie));
            Assert.False(await queue.UsesReportPathsAsync(Path.Combine(directory.FullName, "other.mov")));
        }
        finally
        {
            release.SetResult();
            await check.WaitAsync(TestContext.Current.CancellationToken);
            directory.Delete(true);
        }
    }
}
