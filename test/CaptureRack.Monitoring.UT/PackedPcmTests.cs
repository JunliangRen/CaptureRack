using CaptureRack.Audio;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class PackedPcmTests
{
    [Theory]
    [InlineData(8, "00FF", 0x7F000000)]
    [InlineData(16, "0080FF7F", 0x7FFF0000)]
    [InlineData(24, "000080FFFF7F", 0x7FFFFF00)]
    [InlineData(32, "00000080FFFFFF7F", int.MaxValue)]
    public void PreservesRailsAndSkipsPaddingAndIncompleteTrailingFrame(int bits, string pair, int maximum)
    {
        byte[] samples = Convert.FromHexString(pair);
        byte[] block = [.. samples, 99, 98];
        List<int[]> frames = [];
        PackedPcm.ProcessInterleaved(2, bits, block.Length, [.. block, .. block, .. samples],
            frame => frames.Add(frame.ToArray()));
        Assert.Equal(2, frames.Count);
        Assert.All(frames, frame => Assert.Equal([int.MinValue, maximum], frame));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MeterReadsAllChannelsAndListeningUsesTheRequestedPair(bool listening)
    {
        var meter = new StereoMonitor(CaptureAudioFormat.Pcm32, channels: 4) { Route = AudioMonitorRoute.Pair(1) };
        using var output = new Output(listening);
        var end = TimeSpan.FromMilliseconds(123);
        PackedPcm.Monitor(4, 16, 8, [0, 128, 0, 0, 0, 64, 0, 224], meter, output, end);
        Assert.Equal([1L, 0L, 0L, 0L], meter.CopyChannelClips());
        short[] expected = listening ? [16384, -8192] : [];
        Assert.Equal(expected, output.Data);
        Assert.Equal(listening ? end : (TimeSpan?)null, output.PlayedMediaTime);
    }

    private sealed class Output(bool listening) : IPreviewSpeaker
    {
        public bool Enabled => listening;
        public TimeSpan? PlayedMediaTime { get; private set; }
        public short[] Data { get; private set; } = [];
        public void SubmitPcm16(ReadOnlySpan<short> samples, TimeSpan? mediaEnd = null)
        {
            Data = samples.ToArray();
            PlayedMediaTime = mediaEnd;
        }
        public void Dispose() { }
    }
}
