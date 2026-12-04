using CaptureRack.DirectShow.Windows.FireWire.MsTape;
using CaptureRack.FireWire;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class AvcTapeStatusTests
{
    private static readonly string[] NativeFieldKeys =
    [
        "FwInfoMode", "FwInfoTransportCode", "FwInfoCounter", "FwInfoMediaPresent", "FwInfoMedium",
        "FwInfoPower", "FwInfoSpeed", "FwInfoRecordFormat", "FwInfoPlaybackFormat", "FwInfoInputMode",
        "FwInfoOutputMode", "FwInfoSmpte", "FwInfoAtn"
    ];
    private static readonly string[] Commands =
    [
        "0120D07F", "01205771FFFFFFFF", "0120DA7F7F", "01FFB27F", "0120DB7F",
        "0120D2FFFFFFFFFFFFFFFFFF", "0120D3FFFFFFFFFFFFFFFFFF", "012079FF",
        "012078FF", "01205171FFFFFFFF", "01205271FFFFFFFF"
    ];

    [Theory]
    [InlineData("4296", "FwInfoPlaying")]
    [InlineData("4297", "FwInfoStopped")]
    [InlineData("4298", "FwInfoPaused")]
    [InlineData("4300", "FwInfoFastForward")]
    [InlineData("4301", "FwInfoRewind")]
    [InlineData("4302", "FwInfoRecording")]
    [InlineData("4303", "FwInfoRecording")]
    [InlineData("9999", null)]
    public void NativeModeAndMediaFieldsKeepOrderAndPollingCadence(string value, string? mode)
    {
        var calls = new List<string>();
        int mediaReads = 0;
        var avc = new AvcTapeStatus(request =>
        {
            calls.Add(Convert.ToHexString(request));
            var reply = request.ToArray();
            reply[0] = 0x0c;
            return new(reply, "0x00000000");
        }, () => new("FwInfoMode", value, FireWireReadState.Read, "mode"), () =>
        {
            mediaReads++;
            return [new("FwInfoMediaPresent", "1", FireWireReadState.Read, "present")];
        });
        var now = DateTimeOffset.UnixEpoch;
        var first = avc.Read(now);
        Assert.Equal(Commands, calls);
        Assert.Equal(mode, first.ModeKey);
        Assert.Equal(NativeFieldKeys, first.Fields.Select(f => f.Key));
        Assert.Equal("0x00000000 / 0C20D07F", first.Fields[1].Raw);
        calls.Clear();
        var cached = avc.Read(now.AddMilliseconds(3999));
        Assert.Equal(Commands[..2], calls);
        Assert.Equal(first.Fields.AsEnumerable(), cached.Fields);
        Assert.Equal(1, mediaReads);
        calls.Clear();
        avc.Read(now.AddSeconds(4));
        Assert.Equal(Commands, calls);
        Assert.Equal(2, mediaReads);
    }

    [Theory]
    [InlineData("0C20C375", "FwInfoPlaying")]
    [InlineData("0C20C37D", "FwInfoPaused")]
    [InlineData("0C20C26D", "FwInfoRecording")]
    [InlineData("0C20C27D", "FwInfoPaused")]
    [InlineData("0C20C460", "FwInfoStopped")]
    [InlineData("0C20C475", "FwInfoFastForward")]
    [InlineData("0C20C465", "FwInfoRewind")]
    [InlineData("0C20C445", "FwInfoRewind")]
    [InlineData("0C20C120", null)]
    [InlineData("0C21C375", null)]
    public void AvcOnlyModeComesFromTheReturnedTransportOpcode(string response, string? mode)
    {
        var avc = new AvcTapeStatus(r => new(r[2] == 0xd0 ? Convert.FromHexString(response) : [], "FCP"));
        var info = avc.Read(DateTimeOffset.UnixEpoch);
        Assert.Equal(mode, info.ModeKey);
        Assert.Equal(mode, Assert.Single(info.Fields, f => f.Key == "FwInfoMode").Value);
        Assert.DoesNotContain(info.Fields, f => f.Key == "FwInfoMediaType");
    }

    [Theory]
    [InlineData("0C20577194230201", FireWireReadState.Read, "−01:02:23:14")]
    [InlineData("0C20577114230201", FireWireReadState.Read, "01:02:23:14")]
    [InlineData("0C20577114A30201", FireWireReadState.Unavailable, null)]
    [InlineData("08205771", FireWireReadState.Unsupported, null)]
    [InlineData("0C20517114230201", FireWireReadState.Unavailable, null)]
    [InlineData("0C", FireWireReadState.Unavailable, null)]
    [InlineData("", FireWireReadState.Unavailable, null)]
    public void TimeCounterRejectsShortInvalidAndUnrelatedResponses(string response, FireWireReadState state, string? value)
    {
        var avc = new AvcTapeStatus(r => new(r[2] == 0x57 ? Convert.FromHexString(response) : [], "FCP"));
        var field = Assert.Single(avc.Read(DateTimeOffset.UnixEpoch).Fields, f => f.Key == "FwInfoCounter");
        Assert.Equal(state, field.State);
        Assert.Equal(value, field.Value);
        Assert.Equal($"FCP / {(response.Length == 0 ? "—" : response)}", field.Raw);
    }
}
