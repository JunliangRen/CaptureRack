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

    [Theory]
    [InlineData("short")]
    [InlineData("invalid-data")]
    [InlineData("io")]
    [InlineData("argument")]
    public async Task BadPictureDoesNotRetireConsumerOrCountAsAnOverwrittenFrame(string fault)
    {
        var queue = new CameraPreviewQueue<Picture>();
        var bad = new Picture([1]);
        var good = new Picture([2]);
        queue.Offer(bad);
        await queue.DecodeAsync(packet =>
        {
            if (packet == bad)
            {
                queue.Offer(good);
                queue.Complete();
                return fault switch
                {
                    "short" => new ValueTask<bool>(false),
                    "invalid-data" => throw new InvalidDataException(),
                    "io" => ValueTask.FromException<bool>(new IOException()),
                    "argument" => throw new ArgumentException("Bad camera payload."),
                    _ => throw new InvalidOperationException()
                };
            }
            Released(bad);
            Assert.Same(good, packet);
            Assert.Equal(2, packet.Buffer[0]);
            return new ValueTask<bool>(true);
        }, TestContext.Current.CancellationToken);
        Assert.Equal((1L, 1L, 0L), (queue.Decoded, queue.DecodeFailures, queue.Skipped));
        Released(good);
    }

    [Fact]
    public async Task OnlyTheWaitingPacketIsReplaceableDuringAnAsyncDecode()
    {
        var queue = new CameraPreviewQueue<Picture>();
        var current = new Picture([1]);
        var obsolete = new Picture([2]);
        var last = new Picture([3]);
        queue.Offer(current);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = queue.DecodeAsync(packet =>
            packet == current ? new ValueTask<bool>(gate.Task) : new ValueTask<bool>(packet == last),
            TestContext.Current.CancellationToken);
        queue.Offer(obsolete);
        queue.Offer(last);
        queue.Complete();
        Released(obsolete);
        Assert.Equal(1, current.Buffer[0]);
        gate.SetResult(true);
        await worker.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal((2L, 0L, 1L), (queue.Decoded, queue.DecodeFailures, queue.Skipped));
        Released(current);
        Released(last);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationAndUnexpectedFailuresReleaseCurrentAndPendingFrames(bool cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var queue = new CameraPreviewQueue<Picture>();
        var current = new Picture([1]);
        var next = new Picture([2]);
        var failure = new InvalidOperationException("decoder failed");
        queue.Offer(current);
        var decoding = new TaskCompletionSource<Picture>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task worker = queue.DecodeAsync(packet =>
        {
            decoding.SetResult(packet);
            return new ValueTask<bool>(result.Task);
        }, stop.Token);
        Assert.Same(current, await decoding.Task.WaitAsync(TimeSpan.FromSeconds(5), stop.Token));
        queue.Offer(next);
        queue.Complete();
        if (cancel)
        {
            stop.Cancel();
            result.SetCanceled(stop.Token);
            await worker;
        }
        else
        {
            result.SetException(failure);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => worker));
        }
        Released(current);
        Released(next);
        Assert.Equal((0L, 0L, 0L), (queue.Decoded, queue.DecodeFailures, queue.Skipped));
    }
}
