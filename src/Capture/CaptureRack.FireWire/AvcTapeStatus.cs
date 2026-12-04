using CaptureRack.DirectShow.Windows.FireWire.MsTape;

namespace CaptureRack.FireWire;

internal readonly record struct AvcStatusReply(byte[] Bytes, string Diagnostic, FireWireReadState Failure = FireWireReadState.Unavailable);
internal delegate AvcStatusReply ReadAvcStatus(ReadOnlySpan<byte> request);

internal sealed class AvcTapeStatus(ReadAvcStatus read, Func<FireWireStatusField>? readMode = null,
    Func<FireWireStatusField[]>? readMedia = null)
{
    private FireWireStatusField[] details = [];
    private DateTimeOffset nextDetails;

    public FireWireTransportInfo Read(DateTimeOffset now)
    {
        var mode = readMode?.Invoke();
        ReadOnlySpan<byte> transportRequest = [1, 0x20, 0xd0, 0x7f];
        var transport = read(transportRequest);
        var avMode = Field("FwInfoTransportCode", transportRequest, transport);
        var counter = Avc("FwInfoCounter", [1, 0x20, 0x57, 0x71, 0xff, 0xff, 0xff, 0xff], TimeCounter);
        if (now >= nextDetails)
        {
            details =
            [
                .. readMedia?.Invoke() ?? [],
                Avc("FwInfoMedium", [1, 0x20, 0xda, 0x7f, 0x7f]),
                Avc("FwInfoPower", [1, 0xff, 0xb2, 0x7f], data => data[3] switch { 0x70 => "ON", 0x60 => "OFF", _ => Hex(data) }),
                Avc("FwInfoSpeed", [1, 0x20, 0xdb, 0x7f]),
                Avc("FwInfoRecordFormat", [1, 0x20, 0xd2, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff]),
                Avc("FwInfoPlaybackFormat", [1, 0x20, 0xd3, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff]),
                Avc("FwInfoInputMode", [1, 0x20, 0x79, 0xff]),
                Avc("FwInfoOutputMode", [1, 0x20, 0x78, 0xff]),
                Avc("FwInfoSmpte", [1, 0x20, 0x51, 0x71, 0xff, 0xff, 0xff, 0xff], TimeCounter),
                Avc("FwInfoAtn", [1, 0x20, 0x52, 0x71, 0xff, 0xff, 0xff, 0xff])
            ];
            nextDetails = now.AddSeconds(4);
        }
        var modeKey = mode?.Value switch
        {
            "4296" => "FwInfoPlaying",
            "4297" => "FwInfoStopped",
            "4298" => "FwInfoPaused",
            "4300" => "FwInfoFastForward",
            "4301" => "FwInfoRewind",
            "4302" or "4303" => "FwInfoRecording",
            _ when mode is null && avMode.State == FireWireReadState.Read => Mode(transport.Bytes),
            _ => null
        };
        mode ??= new("FwInfoMode", modeKey, modeKey is null && avMode.State == FireWireReadState.Read
            ? FireWireReadState.Unavailable : avMode.State, avMode.Raw);
        return new(now, modeKey, counter.Value, [mode, avMode, counter, .. details]);
    }

    private static string? Mode(ReadOnlySpan<byte> data) => (data[2], data[3]) switch
    {
        (0xc3, 0x6d or 0x7d) or (0xc2, 0x7d) => "FwInfoPaused",
        (0xc3, >= 0x39 and <= 0x3f) or (0xc4, 0x75) => "FwInfoFastForward",
        (0xc4, 0x45 or 0x65) => "FwInfoRewind",
        (0xc3, _) => "FwInfoPlaying",
        (0xc4, 0x60) => "FwInfoStopped",
        (0xc2, _) => "FwInfoRecording",
        _ => null
    };

    private delegate string? Decode(ReadOnlySpan<byte> data);
    private FireWireStatusField Avc(string key, ReadOnlySpan<byte> request, Decode? decode = null) =>
        Field(key, request, read(request), decode);

    private static FireWireStatusField Field(string key, ReadOnlySpan<byte> request, AvcStatusReply reply, Decode? decode = null)
    {
        ReadOnlySpan<byte> response = reply.Bytes;
        var raw = $"{reply.Diagnostic} / {Hex(response)}";
        if (response.IsEmpty)
            return new(key, null, reply.Failure, raw);
        if (response.Length < 4 || (response[0] & 0x0f) != 0x0c || response[1] != request[1] ||
            (response[2] != request[2] && request[2] != 0xd0))
            return new(key, null, (response[0] & 0x0f) == 8 ? FireWireReadState.Unsupported : FireWireReadState.Unavailable, raw);
        var value = decode is null ? Hex(response[3..]) : decode(response);
        return new(key, value, value is null ? FireWireReadState.Unavailable : FireWireReadState.Read, raw);
    }

    private static string Hex(ReadOnlySpan<byte> bytes) => bytes.IsEmpty ? "—" : Convert.ToHexString(bytes);

    private static string? TimeCounter(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || data[3] != 0x71)
            return null;
        var frames = data[4] & 0x3f;
        if ((frames & 15) > 9 || !Bcd(data[5]) || !Bcd(data[6]) || !Bcd(data[7]))
            return null;
        var sign = (data[4] & 0x80) != 0 ? "−" : "";
        return $"{sign}{data[7]:X2}:{data[6]:X2}:{data[5]:X2}:{frames:X2}";

        static bool Bcd(byte value) => (value & 15) <= 9 && (value >> 4) <= 9;
    }

}
