using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.TestSignals;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class TestSignalWriterTests
{
    [Theory]
    [InlineData(CaptureAudioFormat.Pcm16, 2)]
    [InlineData(CaptureAudioFormat.Pcm32, 4)]
    public async Task MissingPictureUsesOneAudioOnlySlotAndRejectedPcmIsNotAVideoDrop(CaptureAudioFormat format, int bytesPerSample)
    {
        var diagnostics = new LiveEncodingDiagnostics();
        var queue = new TestSignalWriter(1, format, diagnostics);
        var source = new TestSignalGenerator(TestSignalScenario.TimingFaults);
        source.Render(29);
        Assert.True(queue.TryOffer(source, VideoSignal.Present, source.Elapsed));
        var size = source.VideoBytes.Length + source.AudioSamples.Length * bytesPerSample;
        source.Render(30);
        Assert.False(source.HasVideo);
        Assert.False(queue.TryOffer(source, VideoSignal.Present, source.Elapsed));
        var totals = diagnostics.Queue;
        Assert.Equal(1, totals.PeakPackets);
        Assert.Equal(size, totals.PeakBytes);
        Assert.Equal(1, totals.RejectedPackets);
        Assert.Equal(0, totals.RejectedVideoPackets);
        Assert.Equal(1, totals.CapturedVideoPackets);
        queue.Complete();
        queue.Complete();
        var write = queue.Start(() =>
        {
            int count = 0;
            queue.Drain(packet =>
            {
                Assert.Equal(29 * TestSignalGenerator.FrameDuration, packet.VideoTime);
                Assert.Equal(size, packet.Size);
                count++;
            });
            return count;
        });
        Assert.Equal(1, await write.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        source.Render(31);
        Assert.False(queue.TryOffer(source, VideoSignal.Present, source.Elapsed));
        Assert.Equal(totals, diagnostics.Queue);
    }

    [Fact]
    public async Task WorkerFailureClosesQueueAndReleasesAllPendingPairs()
    {
        var source = new TestSignalGenerator(TestSignalScenario.Normal);
        var writer = new TestSignalWriter(3, CaptureAudioFormat.Pcm16, new LiveEncodingDiagnostics());
        for (int i = 0; i < 3; ++i)
        {
            source.Render(i);
            Assert.True(writer.TryOffer(source, VideoSignal.Present, source.Elapsed));
        }
        var failure = new IOException("Simulated disk failure");
        var write = writer.Start(() =>
        {
            writer.Drain(_ => throw failure);
            return 0;
        });
        var error = await Assert.ThrowsAsync<IOException>(() =>
            write.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Same(failure, error);
        Assert.Equal(0, writer.PendingPackets);
        Assert.False(writer.TryOffer(source, VideoSignal.Present, source.Elapsed));
        writer.Complete();
    }
}
