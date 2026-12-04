using CaptureRack.DirectShow.Windows.FireWire.MsTape;
using CaptureRack.FireWire;
using CaptureRack.QualityControl;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class Iec61883Tests
{
    private static byte[] Packet(int dbc, byte[] payload, bool dv = false) =>
        [0, (byte)(dv ? 120 : 6), (byte)(dv ? 0 : 0xc4), (byte)dbc, (byte)(dv ? 0x80 : 0xa0), 0, 0xff, 0xff, .. payload];

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(19)]
    public void RetainsTimestampAndEveryTsByteAcrossIsoBoundariesAndWrap(int blocks)
    {
        byte[] input = new byte[192 * 20];
        new Random(1394).NextBytes(input);
        for (int i = 4; i < input.Length; i += 192) input[i] = 0x47;
        using var output = new MemoryStream();
        var formats = new List<FireWireMediaFormat>();
        var parser = new Iec61883Receiver(formats.Add, sample => { output.Write(sample.Bytes); return true; });
        parser.Feed(Packet(245, new byte[72]), 0);
        for (int index = 0; index < input.Length;)
        {
            int length = Math.Min(blocks * 24, input.Length - index);
            parser.Feed(Packet(0, []), 0);
            parser.Feed(Packet(248 + index / 24, input[index..(index + length)]), 0);
            index += length;
        }
        Assert.Equal(input, output.ToArray());
        Assert.Equal(TsLayout.Ts192, Assert.Single(formats).Transport);
    }

    [Fact]
    public void ConsumerDvPreservesAllDifBytesAndSignalsMissingBlock()
    {
        byte[] data = new byte[480];
        new Random(25).NextBytes(data);
        int deliveries = 0;
        var parser = new Iec61883Receiver(f => Assert.Equal(FireWireMediaFormat.Dv, f), sample =>
        {
            Assert.True(sample.Bytes.SequenceEqual(data));
            deliveries++;
            return true;
        });
        parser.Feed(Packet(255, data, true), 0);
        parser.Feed(Packet(0, data, true), 0);
        Assert.Throws<IOException>(() => parser.Feed(Packet(2, data, true), 0));
        Assert.Equal(2, deliveries);
    }

    [Fact]
    public void RejectsMalformedHeadersFormatsSyncLossAndDeliveryFailure()
    {
        var parser = new Iec61883Receiver(_ => { }, _ => false);
        Assert.Throws<InvalidDataException>(() => parser.Feed(new byte[7], 0));
        Assert.Throws<IOException>(() => parser.Feed([], 9));
        Assert.Throws<InvalidDataException>(() => parser.Feed(Packet(0, new byte[23]), 0));
        var unknown = Packet(0, new byte[24]);
        unknown[1] = 0;
        Assert.Throws<InvalidDataException>(() => parser.Feed(unknown, 0));
        Assert.Throws<InvalidDataException>(() => parser.Feed(Packet(0, new byte[192]), 0));
        Assert.Throws<IOException>(() => parser.Feed(Packet(8, new byte[480], true), 0));
        byte[] ts = new byte[192];
        ts[4] = 0x47;
        Assert.Throws<IOException>(() => parser.Feed(Packet(8, ts), 0));
    }

    [Fact]
    public async Task DecoderWaitingForTapeFormatClosesWithoutLaunchingFfmpeg()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new FireWirePreviewRecovery(pending.Task);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var run = recovery.RunAsync("missing-program", (_, _) => Assert.Fail(), _ => Assert.Fail(), () => Assert.Fail(), stop.Token);
        await stop.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(0, recovery.DecodedFrames);
    }
}
