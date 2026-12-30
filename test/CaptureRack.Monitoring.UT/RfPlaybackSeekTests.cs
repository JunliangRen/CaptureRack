using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfPlaybackSeekTests
{
    private static readonly RfPlaybackFile File = new("tone.s16", 131_072, 20_000_000, false);

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(.00000005, 1)]
    [InlineData(.00000009, 2)]
    [InlineData(.00655355, 131071)]
    [InlineData(.0065536, 131072)]
    [InlineData(1, 131072)]
    public void KeyboardSeekRetainsExactSampleWithoutAPointer(double seconds, long expected)
    {
        var seek = new RfPlaybackSeek();
        seek.Bind(File);
        Assert.Equal(expected, seek.Move(seconds, true, false));
        Assert.False(seek.CanFollowReader);
        Assert.Equal(expected, seek.Commit());
        Assert.Null(seek.Commit());
        Assert.True(seek.CanFollowReader);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void IgnoredChangesCannotQueueAnInspection(bool disabled, bool updating, bool empty)
    {
        var seek = new RfPlaybackSeek();
        seek.Bind(empty ? null : File);
        Assert.Null(seek.Move(.001, !disabled, updating));
        Assert.False(seek.Pending);
        Assert.True(seek.CanFollowReader);
        Assert.Null(seek.Commit());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LatestDragWinsOnceWhetherTimerOrReleaseComesFirst(bool timerFirst)
    {
        var seek = new RfPlaybackSeek();
        seek.Bind(File);
        seek.BeginDrag();
        Assert.False(seek.CanFollowReader);
        Assert.Equal(20_000, seek.Move(.001, true, false));
        Assert.Equal(40_000, seek.Move(.002, true, false));
        Assert.Null(seek.Move(.003, true, true));
        Assert.False(seek.Bind(File));
        Assert.True(seek.Pending);
        if (timerFirst)
        {
            Assert.Equal(40_000, seek.Commit());
            Assert.False(seek.CanFollowReader);
            Assert.Null(seek.EndDrag());
        }
        else Assert.Equal(40_000, seek.EndDrag());
        Assert.True(seek.CanFollowReader);
        Assert.Null(seek.EndDrag());
        Assert.Null(seek.Commit());
    }

    [Fact]
    public void TimerAllowsFurtherMovementDuringTheSameDrag()
    {
        var seek = new RfPlaybackSeek();
        seek.Bind(File);
        seek.BeginDrag();
        seek.Move(.002, true, false);
        Assert.Equal(40_000, seek.Commit());
        Assert.True(seek.PointerDown);
        Assert.False(seek.Pending);
        seek.Move(.001, true, false);
        Assert.Equal(20_000, seek.EndDrag());
        Assert.True(seek.CanFollowReader);
    }

    [Theory]
    [InlineData("close")]
    [InlineData("clear")]
    [InlineData("reopen")]
    [InlineData("rate")]
    [InlineData("iq")]
    public void ReplacementRejectsLateReleaseAndTimer(string action)
    {
        var seek = new RfPlaybackSeek();
        seek.Bind(File);
        seek.BeginDrag();
        seek.Move(.001, true, false);
        var replacement = action switch
        {
            "clear" => null,
            "reopen" => File with { },
            "rate" => File.WithRateMsps(40),
            "iq" => new RfPlaybackFile("radio.cu8", 4096, 1_024_000, true),
            _ => File
        };
        if (action == "close") seek.Cancel();
        else Assert.True(seek.Bind(replacement));
        Assert.True(seek.CanFollowReader);
        Assert.Null(seek.EndDrag());
        Assert.Null(seek.Commit());
        if (replacement != null)
            Assert.Equal(replacement.Rate / 1000, seek.Move(.001, true, false));
    }
}
