using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraInspectorQueriesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationKeepsInspectorBusyUntilReadReturns(bool dispose)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var queries = new CameraInspectorQueries();
        CancellationToken readToken = default;
        bool published = false;
        int finished = 0;
        var running = queries.RunAsync(async token =>
        {
            readToken = token;
            await release.Task;
            token.ThrowIfCancellationRequested();
            published = true;
        }, () => finished++);
        if (dispose) queries.Dispose();
        else queries.Cancel();
        Assert.True(readToken.IsCancellationRequested);
        Assert.Equal(!dispose, queries.IsBusy);
        await queries.RunAsync(_ => throw new InvalidOperationException(), () => finished++);
        release.SetResult();
        await running;
        Assert.False(published);
        Assert.False(queries.IsBusy);
        Assert.Equal(dispose ? 0 : 1, finished);
        await queries.RunAsync(_ => Task.CompletedTask, () => finished++);
        Assert.Equal(dispose ? 0 : 2, finished);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededDiscoveryCannotFinishItsReplacement(bool oldFinishesFirst)
    {
        using var queries = new CameraInspectorQueries();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken retired = default;
        int finished = 0;
        var old = queries.RunAsync(token => { retired = token; return first.Task; }, () => finished += 10);
        var current = queries.RunAsync(_ => second.Task, () => finished++, replace: true);
        Assert.True(retired.IsCancellationRequested);
        if (oldFinishesFirst)
        {
            first.SetResult();
            await old;
            Assert.True(queries.IsBusy);
            Assert.Equal(0, finished);
        }
        second.SetResult();
        await current;
        if (!oldFinishesFirst)
        {
            first.SetResult();
            await old;
        }
        Assert.False(queries.IsBusy);
        Assert.Equal(1, finished);
    }

    [Fact]
    public async Task FailureReleasesInspectorBeforeNotifyingAndKeepsOriginalError()
    {
        using var queries = new CameraInspectorQueries();
        var failure = new IOException("device read");
        bool notified = false;
        var observed = await Assert.ThrowsAsync<IOException>(() => queries.RunAsync(_ => throw failure, () =>
        {
            Assert.False(queries.IsBusy);
            notified = true;
        }));
        Assert.Same(failure, observed);
        Assert.True(notified);
    }

    [Fact]
    public async Task IndependentCancellationPropagatesToTheCaller()
    {
        using var queries = new CameraInspectorQueries();
        using var other = new CancellationTokenSource();
        other.Cancel();
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            queries.RunAsync(_ => Task.FromCanceled(other.Token), () => { }));
        Assert.Equal(other.Token, cancelled.CancellationToken);
        Assert.False(queries.IsBusy);
    }
}
