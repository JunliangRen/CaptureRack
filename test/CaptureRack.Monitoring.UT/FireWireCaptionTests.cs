using CaptureRack.DirectShow.Windows.FireWire.MsTape;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class FireWireCaptionTests
{
    [Theory]
    [InlineData(false, null, null, null, null)]
    [InlineData(false, null, null, "01:02:03;04", "DV · TC 01:02:03;04")]
    [InlineData(true, null, null, "01:02:03:04", "i.LINK · ?")]
    [InlineData(true, "Play", null, null, "i.LINK · playing")]
    [InlineData(true, null, "00:00:00:00", null, "i.LINK · ? · counter 00:00:00:00")]
    [InlineData(true, "Play", "12:34:56:07", "01:02:03:04", "i.LINK · playing · counter 12:34:56:07")]
    public void TransportTakesPrecedenceOverEmbeddedDvTimecode(bool hasTransport, string? mode, string? counter,
        string? timecode, string? expected)
    {
        FireWireTransportInfo? transport = hasTransport ? new(DateTimeOffset.UnixEpoch, mode, counter, []) : null;
        static string Label(string key) => key switch
        {
            "Play" => "playing",
            "FwInfoCounter" => "counter",
            "FwInfoUnavailable" => "?",
            _ => throw new ArgumentException(key)
        };
        Assert.Equal(expected, FireWireTransportInfo.FormatSummary(transport, timecode, Label));
    }
}
