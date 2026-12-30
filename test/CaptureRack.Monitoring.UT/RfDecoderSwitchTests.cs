using CaptureRack.App;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfDecoderSwitchTests
{
    private readonly RfDecoderSession session = new();
    private readonly Queue<Action> turns = [];
    private readonly List<int> applied = [];

    private bool Post(Action action)
    {
        turns.Enqueue(action);
        return true;
    }

    private void Choose(int track) => session.QueueSwitch(Post, () => applied.Add(track));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(20)]
    public void OneUiTurnOpensOnlyTheLastTrack(int changes)
    {
        for (int i = 1; i <= changes; i++) Choose(i);
        Assert.Empty(applied);
        Assert.Single(turns);
        turns.Dequeue()();
        Assert.Equal(changes, Assert.Single(applied));
        Choose(42);
        turns.Dequeue()();
        Assert.Equal([changes, 42], applied);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PauseAppliesTheLatestChoiceButASeekOrCloseDiscardsIt(bool pause)
    {
        Choose(1);
        Choose(2);
        if (pause) session.ApplyPendingSwitch();
        else await session.StopCurrent();
        int count = pause ? 1 : 0;
        Assert.Equal(count, applied.Count);
        Choose(3);
        turns.Dequeue()();
        Assert.Equal(count, applied.Count);
        turns.Dequeue()();
        if (pause) Assert.Equal([2, 3], applied);
        else Assert.Equal(3, Assert.Single(applied));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedDispatcherDoesNotKeepTheNextChoiceWaiting(bool throws)
    {
        void Attempt() => session.QueueSwitch(_ => throws ? throw new InvalidOperationException() : false,
            () => applied.Add(1));
        if (throws) Assert.Throws<InvalidOperationException>(Attempt);
        else Attempt();
        session.ApplyPendingSwitch();
        Choose(2);
        turns.Dequeue()();
        Assert.Equal(2, Assert.Single(applied));
    }

    [Fact]
    public void SelectionWhileApplyingWaitsForItsOwnTurn()
    {
        session.QueueSwitch(Post, () => { applied.Add(1); Choose(2); });
        turns.Dequeue()();
        Assert.Equal(1, Assert.Single(applied));
        turns.Dequeue()();
        Assert.Equal([1, 2], applied);
    }

    [Fact]
    public void FailedSwitchCanBeRetried()
    {
        session.QueueSwitch(Post, () => throw new IOException("speaker unavailable"));
        Assert.Throws<IOException>(turns.Dequeue());
        Choose(3);
        turns.Dequeue()();
        Assert.Equal(3, Assert.Single(applied));
    }
}
