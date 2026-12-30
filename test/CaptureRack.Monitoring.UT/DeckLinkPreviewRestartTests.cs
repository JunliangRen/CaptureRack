using CaptureRack.Studio;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DeckLinkPreviewRestartTests
{
    [Fact]
    public async Task NormalStopNeverReopens()
    {
        var restart = new DeckLinkPreviewRestart();
        await restart.AfterReleaseAsync();
        Assert.False(restart.Pending);
        Assert.False(restart.Take());
    }

    [Fact]
    public async Task InputEditReopensOnceAndOnlyAfterRelease()
    {
        var restart = new DeckLinkPreviewRestart();
        Assert.True(restart.Request());
        Assert.True(restart.Pending);
        Assert.False(restart.Take());
        Assert.False(restart.Request(() => throw new InvalidOperationException()));
        await restart.AfterReleaseAsync();
        Assert.True(restart.Pending);
        Assert.False(restart.Request());
        Assert.True(restart.Take());
        Assert.False(restart.Take());
        Assert.False(restart.Pending);
    }

    [Fact]
    public async Task AncillaryScanRunsOnceAfterReleaseAndBlocksReopeningUntilItFinishes()
    {
        var restart = new DeckLinkPreviewRestart();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        Assert.True(restart.Request(() => { calls++; return gate.Task; }));
        Assert.False(restart.Request());
        Assert.Equal(0, calls);
        var scan = restart.AfterReleaseAsync();
        Assert.False(scan.IsCompleted);
        await restart.AfterReleaseAsync();
        Assert.False(restart.Take());
        Assert.False(restart.Request());
        Assert.True(restart.Pending);
        gate.SetResult();
        await scan;
        Assert.Equal(1, calls);
        Assert.True(restart.Take());
        Assert.False(restart.Take());
    }

    [Fact]
    public async Task FailedReleaseDiscardsThePendingScanAndNextRequestStillWorks()
    {
        var restart = new DeckLinkPreviewRestart();
        Assert.True(restart.Request(() => throw new InvalidOperationException()));
        restart.Cancel();
        await restart.AfterReleaseAsync();
        Assert.False(restart.Take());
        Assert.True(restart.Request());
        await restart.AfterReleaseAsync();
        Assert.True(restart.Take());
    }

    [Fact]
    public async Task CloseDuringScanDoesNotReopen()
    {
        var restart = new DeckLinkPreviewRestart();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(restart.Request(() => gate.Task));
        var completion = restart.AfterReleaseAsync();
        restart.Cancel();
        gate.SetResult();
        await completion;
        Assert.False(restart.Pending);
        Assert.False(restart.Take());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SupersededScanCannotCompleteOrCancelAnotherRequest(bool fault)
    {
        var restart = new DeckLinkPreviewRestart();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(restart.Request(() => first.Task));
        var previous = restart.AfterReleaseAsync();
        restart.Cancel();
        Assert.True(restart.Request(() => second.Task));
        var current = restart.AfterReleaseAsync();
        if (fault)
        {
            first.SetException(new IOException());
            await Assert.ThrowsAsync<IOException>(() => previous);
        }
        else
        {
            first.SetResult();
            await previous;
        }
        Assert.True(restart.Pending);
        Assert.False(restart.Take());
        second.SetResult();
        await current;
        Assert.True(restart.Take());
    }

    [Fact]
    public async Task UnexpectedScanFaultDoesNotLeavePendingRestart()
    {
        var restart = new DeckLinkPreviewRestart();
        var failure = new IOException();
        Assert.True(restart.Request(() => Task.FromException(failure)));
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(restart.AfterReleaseAsync));
        Assert.False(restart.Pending);
        Assert.False(restart.Take());
    }
}
