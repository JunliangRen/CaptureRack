using System.Collections.Concurrent;
using CaptureRack.Core.Settings;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class SettingsWriteQueueTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveWriteFinishesAndOnlyTheLatestPendingSnapshotCanFollow(bool discard)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = new ConcurrentQueue<string>();
        var queue = new SettingsWriteQueue<string>(snapshot =>
        {
            if (snapshot == "first")
            {
                entered.SetResult();
                Assert.True(release.Task.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            }
            written.Enqueue(snapshot);
        }, ex => Assert.Fail(ex?.Message));
        queue.Enqueue("first");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Task drain;
        try
        {
            Parallel.For(0, 12, i => queue.Enqueue(i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            queue.Enqueue("final");
            drain = queue.DrainAsync(discard);
            Assert.False(drain.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await drain.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        string[] expected = discard ? ["first"] : ["first", "final"];
        Assert.Equal(expected, written.ToArray());
        queue.Enqueue("next");
        await queue.DrainAsync();
        Assert.Equal("next", written.Last());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSnapshotCanBeRetriedAndRecoveryIsReportedOnce(bool accessDenied)
    {
        var notices = new List<Exception?>();
        var writes = new List<string>();
        Exception error = accessDenied ? new UnauthorizedAccessException() : new IOException();
        var queue = new SettingsWriteQueue<string>(value =>
        {
            writes.Add(value);
            if (writes.Count == 1) throw error;
        }, notices.Add);
        foreach (var value in new[] { "same", "same", "next" })
        {
            queue.Enqueue(value);
            await queue.DrainAsync();
        }
        Assert.Equal(["same", "same", "next"], writes);
        Assert.Equal([error, null], notices);
    }

    [Fact]
    public async Task UnexpectedWriterFailureIsObservableAndTheNextRequestCanRun()
    {
        var queue = new SettingsWriteQueue<string>(value =>
        {
            if (value == "broken") throw new InvalidOperationException();
        }, ex => Assert.Fail(ex?.Message));
        queue.Enqueue("broken");
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.DrainAsync());
        queue.Enqueue("fixed");
        await queue.DrainAsync();
    }
}
