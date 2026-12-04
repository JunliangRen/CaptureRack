using System.Runtime.InteropServices;
using CaptureRack.FireWire;
using static CaptureRack.DirectShow.Windows.Interop.DirectShowInterop;
using CaptureRack.DirectShow.Windows.Interop;

namespace CaptureRack.DirectShow.Windows.FireWire.MsTape;

internal sealed unsafe class FireWireTransportReader : IDisposable
{
    private const int EdBase = 0x1000;
    private const int RawExternalCommand = EdBase + 920;
    private static readonly Guid TransportId = new("A03CD5F0-3045-11cf-8C44-00AA006B6814");
    private readonly ComReference reference;
    private readonly AvcTapeStatus status;

    private FireWireTransportReader(ComReference reference)
    {
        this.reference = reference;
        status = new(ReadAvc, () => Status("FwInfoMode", EdBase + 500), () =>
            [Status("FwInfoMediaPresent", EdBase + 505), Status("FwInfoMediaType", EdBase + 511), Status("FwInfoMediaLength", EdBase + 506)]);
    }

    public static FireWireTransportReader? Open(nint source) =>
        Marshal.QueryInterface(source, in TransportId, out var ptr) == 0 && ptr != 0
            ? new(new ComReference(ptr)) : null;

    public FireWireTransportInfo Read() => status.Read(DateTimeOffset.Now);

    private FireWireStatusField Status(string key, int selector)
    {
        var value = int.MinValue;
        var ptr = reference.Value;
        var hr = ((delegate* unmanaged[Stdcall]<nint, int, int*, int>)Method(ptr, 8))(ptr, selector, &value);
        var state = hr == 0 && value != int.MinValue ? FireWireReadState.Read : Failure(hr);
        return new(key, state == FireWireReadState.Read ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
            state, $"0x{hr:X8} / 0x{value:X8}");
    }

    private AvcStatusReply ReadAvc(ReadOnlySpan<byte> request)
    {
        // MSTape's ED_RAW_EXT_DEV_CMD reads and writes the status frame in this in/out buffer.
        Span<byte> buffer = stackalloc byte[512];
        buffer.Clear();
        request.CopyTo(buffer);
        var length = request.Length;
        var ptr = reference.Value;
        int hr;
        fixed (byte* data = buffer)
            hr = ((delegate* unmanaged[Stdcall]<nint, int, int*, byte*, int>)Method(ptr, 9))(ptr, RawExternalCommand, &length, data);

        var response = length >= 3 && length <= buffer.Length && hr == 0 ? buffer[..length] : [];
        return new(response.ToArray(), $"0x{hr:X8}", Failure(hr));
    }

    private static FireWireReadState Failure(int hr) => hr is 0x32 or unchecked((int)0x80070032) or
        unchecked((int)0x80004001) or unchecked((int)0x80004002) ? FireWireReadState.Unsupported : FireWireReadState.Unavailable;

    public void Dispose() => reference.Dispose();
}
