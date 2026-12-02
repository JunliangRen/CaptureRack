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
            Assert.True(await queue.UsesReportPathsAsync(sibling));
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
