using CaptureRack.App;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfInspectionRequestsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateSearchCannotReplaceNewSelectionOrClearItsBusyState(bool lateFailure)
    {
        var requests = new RfInspectionRequests();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int? displayed;
        async Task CompleteFirstAsync()
        {
            using var search = requests.Begin(TestContext.Current.CancellationToken);
            await release.Task.WaitAsync(TestContext.Current.CancellationToken);
            if (search.IsCurrent) displayed = lateFailure ? null : 12;
        }

        var first = CompleteFirstAsync();
        using var second = requests.Begin(TestContext.Current.CancellationToken);
        displayed = 24;
        release.SetResult();
        await first;
        Assert.Equal(24, displayed);
        Assert.True(requests.IsPending);
        Assert.True(second.IsCurrent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResumeOrCloseRevokesAWorkerEvenWhenItsContinuationIsAlreadyQueued(bool close)
    {
        var requests = new RfInspectionRequests();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var old = requests.Begin(lifetime.Token);
        if (close) lifetime.Cancel();
        else requests.Cancel();
        Assert.True(old.Token.IsCancellationRequested);
        Assert.False(old.IsCurrent);
        Assert.False(requests.IsPending);
        if (!close)
        {
            using var next = requests.Begin(lifetime.Token);
            Assert.True(next.IsCurrent);
            Assert.False(next.Token.IsCancellationRequested);
        }
    }

    [Fact]
    public void EarlierCompletionCannotRetireReplacementDuringCancellationCallback()
    {
        var requests = new RfInspectionRequests();
        RfInspectionRequests.Request next;
        using (var first = requests.Begin(TestContext.Current.CancellationToken))
        {
            bool wasCurrent = true;
            using var registration = first.Token.Register(() => wasCurrent = first.IsCurrent);
            next = requests.Begin(TestContext.Current.CancellationToken);
            Assert.False(wasCurrent);
        }
        using (next) Assert.True(next.IsCurrent);
        Assert.False(requests.IsPending);
    }
}
