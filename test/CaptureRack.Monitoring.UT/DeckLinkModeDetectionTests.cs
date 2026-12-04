using System.Runtime.InteropServices;
using CaptureRack.DeckLink;
using CaptureRack.Studio;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DeckLinkModeDetectionTests
{
    private static readonly VideoMode Sd = new(1, "SD", 720, 576, 1, 25, 0);
    private static readonly VideoMode Hd = new(2, "HD", 1920, 1080, 1, 25, 0);
    private static readonly VideoInputSource Route = new(1, "SDI", [Sd, Hd], [Sd]);
    private static readonly CaptureDevice Device = new(0, "Fixture", "SDI", "Embedded", [Sd, Hd], true, true, [Route], [], false);
    private static readonly DeckLinkModeDetection.Input Selection = new(Device, Route, CapturePixelFormat.V210);

    [Fact]
    public async Task FollowsLockLossAndRecoveryAndRetainsDimensionsUntilSelectionChanges()
    {
        uint? id = null;
        bool fail = false;
        var detection = new DeckLinkModeDetection((device, route) =>
        {
            Assert.Same(Device, device);
            Assert.Equal(Route.Id, route);
            return fail ? throw new COMException() : id;
        });
        var changes = new List<(VideoMode?, bool)>();
        Task Refresh() => detection.RefreshAsync(() => true, (mode, changed) => changes.Add((mode, changed)));
        await Refresh();
        Assert.Empty(changes);
        Assert.True(detection.Select(Selection));
        await detection.RefreshAsync(() => false, (_, _) => Assert.Fail("Inactive poll published"));
        Assert.Empty(changes);
        id = Sd.Id;
        await Refresh();
        Assert.False(detection.Select(Selection));
        await Refresh();
        id = Hd.Id;
        fail = true;
        await Refresh();
        Assert.Same(Sd, detection.Observed);
        fail = false;
        await Refresh();
        id = null;
        await Refresh();
        Assert.Null(detection.Observed);
        Assert.Same(Hd, detection.LastLocked);
        id = 99;
        await Refresh();
        id = Sd.Id;
        await Refresh();
        Assert.Equal(new (VideoMode?, bool)[] { (Sd, true), (Sd, false), (Hd, true), (null, true), (null, false), (Sd, true) }, changes);
        Assert.True(detection.Select(Selection with { Format = CapturePixelFormat.Uyvy }));
        Assert.Null(detection.LastLocked);
        id = Hd.Id; // Not available at the new depth.
        await Refresh();
        Assert.Null(detection.Observed);
        Assert.Null(detection.LastLocked);
    }

    [Theory]
    [InlineData("route")]
    [InlineData("device")]
    [InlineData("format")]
    [InlineData("away and back")]
    [InlineData("session started")]
    public async Task LateSdkResultCannotOverwriteTheCurrentSelection(string transition)
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        int calls = 0;
        var detection = new DeckLinkModeDetection((_, _) =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), token));
            return Sd.Id;
        });
        detection.Select(Selection);
        bool idle = true;
        int updates = 0;
        Task Refresh() => detection.RefreshAsync(() => idle, (_, _) => updates++);
        var pending = Refresh();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            await Refresh();
            Assert.Equal(1, calls);
            switch (transition)
            {
                case "route": detection.Select(Selection with { Route = Route with { Id = 2 } }); break;
                case "device": detection.Select(Selection with { Device = Device with { Index = 1 } }); break;
                case "format": detection.Select(Selection with { Format = CapturePixelFormat.Uyvy }); break;
                case "away and back": detection.Select(null); detection.Select(Selection); break;
                case "session started": idle = false; break;
            }
        }
        finally { release.Set(); await pending; }
        Assert.Equal(0, updates);
        Assert.Null(detection.LastLocked);
        idle = true;
        await Refresh();
        Assert.Equal(2, calls);
        Assert.Same(Sd, detection.Observed);
    }
}
