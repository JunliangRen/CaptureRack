using CaptureRack.Core;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CapturePacketCounterTests
{
    [Fact]
    public void MixedPacketsKeepTheFirstDeliveryAndOriginalDriverCounterSemantics()
    {
        var counter = new CapturePacketCounter();
        var empty = counter.Snapshot();
        Assert.Equal(new CapturePacketStatistics(0, 0, 0, 0, 0, null, null, null, null, null, null), empty);
        counter.Receive(new([], true));
        counter.Receive(new([], false, TimeSpan.FromTicks(50), TimeSpan.FromTicks(60)), 4096);
        var middle = counter.Snapshot();
        counter.Receive(new(new byte[2], true, TimeSpan.FromTicks(30), null));
        counter.Receive(new([], false, TimeSpan.FromTicks(30), TimeSpan.FromTicks(31)));
        counter.Receive(new([], false, null, TimeSpan.FromTicks(100)));
        var first = new CapturePacketInfo(0, null, null, true);
        Assert.Equal(new CapturePacketStatistics(5, 4098, 3, 1, 1, 50, 30, 31, 0, 4096, first), counter.Snapshot());
        Assert.Equal(new CapturePacketStatistics(2, 4096, 1, 0, 0, 50, 50, 60, 0, 4096, first), middle);
        Assert.Throws<ArgumentOutOfRangeException>(() => counter.Receive(new([], false), -1));
        Assert.Equal(5, counter.Snapshot().Samples);
    }

    [Fact]
    public void ConcurrentCountersKeepEachDeliveryExactlyOnce()
    {
        var video = new CapturePacketCounter();
        var audio = new CapturePacketCounter();
        Parallel.For(0, 400, i =>
        {
            var firstTrack = i % 2 == 0;
            (firstTrack ? video : audio).Receive(new([], true), firstTrack ? 13 : 24);
        });
        Assert.Equal(200, video.Snapshot().Samples);
        Assert.Equal(2600, video.Snapshot().Bytes);
        Assert.Equal(199, video.Snapshot().DiscontinuitiesAfterFirst);
        Assert.Equal(4800, audio.Snapshot().Bytes);
        Assert.Equal(24, audio.Snapshot().First!.Bytes);
    }
}
