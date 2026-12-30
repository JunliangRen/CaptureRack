using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraPreviewQueueTests
{
    private sealed class Picture(ReadOnlySpan<byte> source) : CameraPreviewPacket(source);

    private static void Released(Picture packet) =>
        Assert.Throws<ObjectDisposedException>(() => packet.Buffer);

    [Fact]
    public void BorrowedInputIsCopiedAndOnlyTheUnreadSlotCanBeReplaced()
    {
        var queue = new CameraPreviewQueue<Picture>();
        byte[] source = [1, 2, 3];
        queue.Offer(new(source));
        source[0] = 0;
        Assert.True(queue.Reader.TryRead(out var decoding));
        var old = new Picture(source);
        queue.Offer(old);
        queue.Offer(new([4, 5]));
        Released(old);
        Assert.Equal(1, queue.Skipped);
        Assert.Equal(new byte[] { 1, 2, 3 }, decoding.Buffer[..decoding.Length]);
        Assert.True(queue.Reader.TryRead(out var last));
        Assert.Equal(new byte[] { 4, 5 }, last.Buffer[..last.Length]);
        decoding.Dispose();
        decoding.Dispose();
        Released(decoding);
        last.Dispose();
        Released(last);
    }

    [Fact]
    public async Task CompletionLeavesLastFrameReadableAndReleasesLateArrivalsWithoutCountingDrops()
    {
        var queue = new CameraPreviewQueue<Picture>();
        var pending = new Picture([18]);
        var late = new Picture([19]);
        queue.Offer(pending);
        queue.Complete();
        queue.Complete();
        queue.Offer(late);
        Released(late);
        Assert.False(queue.Reader.Completion.IsCompleted);
        Assert.True(queue.Reader.TryRead(out var current));
        Assert.Same(pending, current);
        current.Dispose();
        await queue.Reader.Completion.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(0, queue.Skipped);
    }

    [Fact]
    public void StopCanDrainBeforeAndAfterTheLastCallback()
    {
        var queue = new CameraPreviewQueue<Picture>();
        var first = new Picture([1]);
        var second = new Picture([2]);
        queue.Offer(first);
        queue.DiscardPending();
        Released(first);
        queue.Offer(second);
        queue.Complete();
        queue.DiscardPending();
        queue.DiscardPending();
        Released(second);
        Assert.Equal(0, queue.Skipped);
        Assert.True(queue.Reader.Completion.IsCompletedSuccessfully);
    }

    [Fact]
    public void ConcurrentPublishersRetainOneOwnerAndCountEachReplacementOnce()
    {
        var queue = new CameraPreviewQueue<Picture>();
        var packets = Enumerable.Range(0, 512).Select(i => new Picture([(byte)i])).ToArray();
        Parallel.ForEach(packets, queue.Offer);
        queue.Complete();
        Assert.Equal(packets.Length - 1, queue.Skipped);
        Assert.True(queue.Reader.TryRead(out var final));
        Assert.Contains(final, packets);
        Assert.Equal(1, final.Length);
        Assert.Equal((byte)Array.IndexOf(packets, final), final.Buffer[0]);
        final.Dispose();
        Assert.All(packets, Released);
        Assert.Equal(0, new CameraPreviewQueue<Picture>().Skipped);
    }
}
