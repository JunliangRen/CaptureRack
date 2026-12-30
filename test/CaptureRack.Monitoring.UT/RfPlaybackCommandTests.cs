using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfPlaybackCommandTests
{
    [Theory]
    [InlineData(StudioShortcut.Preview, "play")]
    [InlineData(StudioShortcut.PlayPause, "play")]
    [InlineData(StudioShortcut.PreviousField, "back")]
    [InlineData(StudioShortcut.NextField, "forward")]
    public void EachGestureUsesOnlyItsOwnAvailabilityAndFiresOnce(StudioShortcut command, string expected)
    {
        for (int mask = 0; mask < 8; mask++)
        {
            bool play = (mask & 1) != 0, previous = (mask & 2) != 0, next = (mask & 4) != 0;
            var actions = new RfPlaybackCommands(() => play, () => previous, () => next);
            var deliveries = new List<string>();
            actions.ToggleRequested += () => deliveries.Add("play");
            actions.StepRequested += forward => deliveries.Add(forward ? "forward" : "back");
            bool enabled = expected switch { "play" => play, "back" => previous, _ => next };
            Assert.Equal(enabled, actions.TryInvoke(command));
            if (enabled) Assert.Equal(expected, Assert.Single(deliveries));
            else Assert.Empty(deliveries);
        }
    }

    [Fact]
    public void KeyRepeatRechecksTheCurrentSeekAndReader()
    {
        bool busy = false;
        bool Ready() => !busy;
        var actions = new RfPlaybackCommands(Ready, Ready, Ready);
        var delivered = new List<bool>();
        actions.ToggleRequested += () => throw new InvalidOperationException();
        actions.StepRequested += forward => { delivered.Add(forward); busy = true; };
        Assert.True(actions.TryInvoke(StudioShortcut.NextField));
        Assert.False(actions.TryInvoke(StudioShortcut.NextField));
        Assert.False(actions.TryInvoke(StudioShortcut.PlayPause));
        Assert.False(actions.TryInvoke(StudioShortcut.PreviousField));
        busy = false;
        Assert.True(actions.TryInvoke(StudioShortcut.PreviousField));
        Assert.Collection(delivered, first => Assert.True(first), second => Assert.False(second));
    }

    [Fact]
    public void UnboundOrUnrelatedCommandsRemainAvailableToTheHost()
    {
        var actions = new RfPlaybackCommands(() => true, () => true, () => true);
        foreach (var command in Enum.GetValues<StudioShortcut>()) Assert.False(actions.TryInvoke(command));
        actions.ToggleRequested += () => throw new InvalidOperationException();
        actions.StepRequested += _ => throw new InvalidOperationException();
        foreach (var command in Enum.GetValues<StudioShortcut>())
        {
            if (command is StudioShortcut.Preview or StudioShortcut.PlayPause or
                StudioShortcut.PreviousField or StudioShortcut.NextField) continue;
            Assert.False(actions.TryInvoke(command));
        }
    }
}
