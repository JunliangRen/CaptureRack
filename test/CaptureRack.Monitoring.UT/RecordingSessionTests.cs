using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RecordingSessionTests
{
    private sealed record Clip(string Path);
    private readonly RecordingSession<Clip> session = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingDuringOpenWaitsForItsResultAndDoesNotRepeatCommands(bool fail)
    {
        var source = new TaskCompletionSource<Clip>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clip = new Clip("first.mov");
        var events = new List<string>();
        var start = session.StartAsync(() => source.Task, opened =>
        {
            Assert.Same(clip, opened);
            Assert.Same(clip, session.Active);
            Assert.True(session.IsTransitioning);
            Assert.False(session.IsFinishing);
            events.Add("opened " + opened.Path);
        });
        Assert.Null(session.Active);
        Assert.Same(session.WhenIdle, session.StartAsync(() => throw new InvalidOperationException()));
        Assert.Same(session.WhenIdle, session.FinishAsync(_ => throw new InvalidOperationException()));
        var close = session.DrainAsync(() => session.FinishAsync(current =>
        {
            Assert.Same(clip, current);
            events.Add("closed " + current.Path);
            return Task.CompletedTask;
        }));
        Assert.False(close.IsCompleted);
        if (fail)
        {
            source.SetException(new IOException("open failed"));
            await Assert.ThrowsAsync<IOException>(() => start);
        }
        else
        {
            source.SetResult(clip);
            await start;
        }
        await close.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(fail ? Array.Empty<string>() : ["opened first.mov", "closed first.mov"], events);
        Assert.Null(session.Active);
        Assert.False(session.IsTransitioning);
        await session.StartAsync(() => Task.FromResult(clip));
        Assert.Same(clip, session.Active);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualStopOwnsCompletionAndReleasesWaitersEvenOnFailure(bool fail)
    {
        var clip = new Clip("first.mkv");
        await session.StartAsync(() => Task.FromResult(clip));
        await session.StartAsync(() => throw new InvalidOperationException("duplicate"));
        var publish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool requested = false;
        Clip? finishing = null;
        var stop = session.FinishAsync(current =>
        {
            Assert.True(requested);
            finishing = current;
            return publish.Task;
        }, () => requested = session.IsFinishing);
        Assert.True(session.IsTransitioning);
        Assert.Same(clip, finishing);
        Assert.False(session.TryReleaseCompleted(clip));
        Assert.Same(clip, session.Active);
        Assert.Same(session.WhenIdle, session.StartAsync(() => throw new InvalidOperationException()));
        Assert.Same(session.WhenIdle, session.FinishAsync(_ => throw new InvalidOperationException()));
        var drain = session.DrainAsync(() => throw new InvalidOperationException("double stop"));
        Assert.False(drain.IsCompleted);
        if (fail)
        {
            publish.SetException(new IOException("report failed"));
            await Assert.ThrowsAsync<IOException>(() => stop);
        }
        else
        {
            publish.SetResult();
            await stop;
        }
        await drain.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(session.IsTransitioning);
        Assert.False(session.IsFinishing);
        Assert.Null(session.Active);
        var next = clip with { };
        await session.StartAsync(() => Task.FromResult(next));
        Assert.False(session.TryReleaseCompleted(clip));
        Assert.Same(next, session.Active);
        Assert.True(session.TryReleaseCompleted(next));
        Assert.False(session.TryReleaseCompleted(next));
    }

    [Fact]
    public async Task WriterCanEndBeforeTheOpenCallbackReturns()
    {
        await session.StartAsync(() => Task.FromResult(new Clip("first.mov")),
            clip => Assert.True(session.TryReleaseCompleted(clip)));
        await session.FinishAsync(_ => throw new InvalidOperationException("already ended"));
        Assert.Null(session.Active);
        Assert.False(session.IsTransitioning);
    }

    [Fact]
    public async Task RejectedStopPreservesAttachmentButAFailedWriterReleasesIt()
    {
        var clip = new Clip("first.mov");
        await Assert.ThrowsAsync<IOException>(() => session.StartAsync(() => throw new IOException()));
        await session.StartAsync(() => Task.FromResult(clip));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.FinishAsync(
            _ => throw new IOException(), () => throw new InvalidOperationException()));
        Assert.Same(clip, session.Active);
        Assert.False(session.IsFinishing);
        await Assert.ThrowsAsync<IOException>(() => session.FinishAsync(_ => throw new IOException()));
        Assert.Null(session.Active);
        Assert.True(session.WhenIdle.IsCompletedSuccessfully);
    }
}
