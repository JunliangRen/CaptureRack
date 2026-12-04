using System.Runtime.InteropServices;
using CaptureRack.Camera;
using CaptureRack.DirectShow.Windows.Interop;
using static CaptureRack.DirectShow.Windows.Interop.DirectShowInterop;

namespace CaptureRack.DirectShow.Windows.Capture;

public sealed record DirectShowInputRoute(int OutputPin, CameraInput Input);

internal static unsafe class DirectShowCrossbar
{
    internal static readonly Guid InterfaceId = new("C6E13380-30AC-11D0-A18C-00A0C9118956");

    internal static (DirectShowInputRoute[] Choices, DirectShowInputRoute? Current) Read(nint bar, nint captureFilter = 0)
    {
        if (bar == 0) return ([], null);
        int outputs = 0, inputs = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, int*, int*, int>)Method(bar, 3))(bar, &outputs, &inputs), "Read crossbar pin counts");
        if (outputs is < 0 or > 1024 || inputs is < 0 or > 1024)
            throw new InvalidDataException("Invalid DirectShow crossbar pin count.");

        int decoder = ResolveOutput(bar, captureFilter, outputs);
        if (decoder < 0) return ([], null);

        List<(int Pin, string Name)> pins = [];
        for (int pin = 0; pin < inputs; pin++)
        {
            string? name = PhysicalType(bar, true, pin) switch
            {
                1 => "Tuner",
                2 => "Composite",
                3 => "S-Video",
                4 => "RGB",
                5 => "Component",
                6 => "Serial Digital",
                7 => "Parallel Digital",
                8 => "SCSI",
                9 => "AUX",
                10 => "IEEE 1394",
                11 => "USB",
                14 => "SCART",
                15 => "Black",
                _ => null
            };
            if (name != null && PinPair(bar, 4, decoder, pin) == Ok) pins.Add((pin, name));
        }
        var choices = pins.Select(p => new DirectShowInputRoute(decoder, new((uint)p.Pin,
            pins.Count(other => other.Name == p.Name) > 1 ? $"{p.Name} (#{p.Pin})" : p.Name))).ToArray();
        int current = RoutedInput(bar, decoder);
        return (choices, Array.Find(choices, route => route.Input.Index == current));
    }

    private static int ResolveOutput(nint bar, nint captureFilter, int outputs)
    {
        HashSet<int> videoOutputs = [];
        int decoder = -1;
        for (int pin = 0; pin < outputs; pin++)
        {
            int type = PhysicalType(bar, false, pin);
            if (type < 0) return -1;
            if (type is >= 1 and <= 15) videoOutputs.Add(pin);
            if (type == 12) decoder = pin; // PhysConn_Video_VideoDecoder
        }
        if (videoOutputs.Count == 1 && decoder >= 0) return decoder;
        if (videoOutputs.Count == 0 || captureFilter == 0) return -1;

        Guid filterId = BaseFilter;
        int hr = Marshal.QueryInterface(bar, in filterId, out var ptr);
        using var filter = new ComReference(ptr);
        if (hr != Ok || filter.Value == 0) return -1;
        return ConnectedOutput(filter.Value, captureFilter, outputs, videoOutputs);
    }

    private static int ConnectedOutput(nint filter, nint captureFilter, int outputCount, HashSet<int> videoOutputs)
    {
        Guid unknown = new("00000000-0000-0000-C000-000000000046");
        using var capture = Query(captureFilter, unknown, "Identify the capture filter");
        nint enumeration = 0;
        int hr = PointerOut(filter, 10, &enumeration);
        using var pins = new ComReference(enumeration);
        if (hr != Ok || pins.Value == 0) return -1;
        int index = 0, match = -1;
        // IAMCrossbar counts each direction separately. Every output occupies an index, including audio.
        while (DirectShowDiscovery.ReadNext(pins.Value) is var item && item != 0)
        {
            using var pin = new ComReference(item);
            int direction = -1;
            if (IntOut(item, 9, &direction) != Ok || direction is not (0 or 1)) return -1;
            if (direction == 0) continue;
            int output = index++;
            if (!videoOutputs.Contains(output)) continue;
            nint peer = 0;
            hr = PointerOut(item, 6, &peer); // IPin::ConnectedTo
            using var connected = new ComReference(peer);
            if (hr == NotConnected) continue;
            if (hr != Ok || peer == 0) return -1;
            DirectShowPinInfo info = default;
            hr = ((delegate* unmanaged[Stdcall]<nint, DirectShowPinInfo*, int>)Method(peer, 8))(peer, &info);
            using var owner = new ComReference(info.Filter);
            if (hr != Ok || owner.Value == 0 || info.Direction != 0) return -1;
            using var identity = Query(owner.Value, unknown, "Identify the downstream filter");
            if (identity.Value != capture.Value) continue;
            if (match >= 0) return -1;
            match = output;
        }
        return index == outputCount ? match : -1;
    }

    internal static void Select(nint bar, DirectShowInputRoute requested, nint captureFilter = 0)
    {
        var (choices, current) = Read(bar, captureFilter);
        if (!choices.Contains(requested))
            throw new IOException("The requested DirectShow video input is no longer available.");
        if (current == requested) return;
        int hr = PinPair(bar, 5, requested.OutputPin, checked((int)requested.Input.Index));
        if (hr != Ok) throw new IOException($"DirectShow rejected video input {requested.Input.Name} (0x{hr:X8}).");
        Confirm(bar, requested, captureFilter);
    }

    internal static void Confirm(nint bar, DirectShowInputRoute requested, nint captureFilter = 0)
    {
        if (Read(bar, captureFilter).Current != requested)
            throw new IOException($"DirectShow did not confirm video input {requested.Input.Name}.");
    }

    private static int RoutedInput(nint bar, int output)
    {
        int pin = -1;
        return ((delegate* unmanaged[Stdcall]<nint, int, int*, int>)Method(bar, 6))(bar, output, &pin) == Ok ? pin : -1;
    }

    private static int PhysicalType(nint bar, bool input, int pin)
    {
        int related = -1, type = 0;
        return ((delegate* unmanaged[Stdcall]<nint, int, int, int*, int*, int>)Method(bar, 7))(
            bar, input ? 1 : 0, pin, &related, &type) == Ok ? type : -1;
    }

    private static int PinPair(nint bar, int slot, int output, int input) =>
        ((delegate* unmanaged[Stdcall]<nint, int, int, int>)Method(bar, slot))(bar, output, input);
}
