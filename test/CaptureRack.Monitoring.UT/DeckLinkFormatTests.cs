using CaptureRack.Audio;
using CaptureRack.DeckLink;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public class DeckLinkFormatTests
{
    [Theory]
    [InlineData(1, 16, 16, 16)]
    [InlineData(2, 8, 16, 8)]
    [InlineData(1, 6, 8, 2)]
    [InlineData(4, 16, 16, 2)]
    [InlineData(16, 16, 8, 2)]
    public void InputRoutingConstrainsRecordedChannels(uint connection, int deviceLimit, uint requested, uint expected)
    {
        Assert.Equal(expected, CaptureAudio.NormalizeChannels(requested, deviceLimit, connection));
    }

    [Theory]
    [InlineData(CapturePixelFormat.V210, 2048)]
    [InlineData(CapturePixelFormat.Uyvy, 1442)]
    public void EstimateUsesStoredStrideAndSelectedPcm(CapturePixelFormat format, int stride)
    {
        var mode = new VideoMode(1, "input", 721, 576, 1, 25, 0);
        Assert.Equal(stride * 576 * 25 + 48000d * 8 * 4,
            DeckLinkCapture.EstimateRecordingBytesPerSecond(mode, format, CaptureAudioFormat.Pcm32, 8));
    }

    [Fact]
    public void ModeListsAndVancLineMappingRetainTheirSelectionRules()
    {
        var first = new VideoMode(1, "HD", 1920, 1080, 1001, 30000, 0);
        var second = new VideoMode(2, "SD", 720, 480, 1001, 30000, 0);
        var input = new VideoInputSource(1, "SDI", [first], [second]);
        Assert.Equal(first, Assert.Single(input.ModesFor(CapturePixelFormat.V210)));
        Assert.Equal(second, Assert.Single(input.ModesFor(CapturePixelFormat.Uyvy)));
        Assert.True(DeckLinkCapture.IsVancScanInput(input.Id));
        Assert.False(DeckLinkCapture.IsVancScanInput(2));
        var selected = new VancInputOptions(true);
        Assert.Equal(new VancInputOptions(true, 18, 21, 0), selected.WithDetectedLines(
            [new(21, VancLineKind.Caption608), new(18, VancLineKind.AncPacket), new(18, VancLineKind.Caption608),
             new(20, VancLineKind.Waveform), new(31, VancLineKind.AncPacket)]));
        Assert.Null(selected.WithDetectedLines([]));
    }
}
