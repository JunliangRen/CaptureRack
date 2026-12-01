using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CaptureRack.SignalCapture;

internal sealed unsafe class LibUsbDevice(nint context, nint handle) : DomesdayTransport
{
    private int claimed = -1;
    private int? originalAlternate;
    private uint controlTimeout = 1000;

    public static IReadOnlyList<RfUsbDevice> List()
    {
        var result = new List<RfUsbDevice>();
        LibUsb.Check(LibUsb.Init(out var ctx), "Initialize libusb");
        try { Visit(ctx, (device, _) => { result.Add(device); return false; }); }
        finally { LibUsb.Exit(ctx); }
        return result;
    }

    private static void Visit(nint ctx, Func<RfUsbDevice, nint, bool> visit)
    {
        nint count = LibUsb.GetDevices(ctx, out var devices);
        if (count < 0) throw new LibUsbException("Enumerate USB devices", (int)count);
        try
        {
            byte* descriptor = stackalloc byte[18];
            byte* ports = stackalloc byte[8];
            for (nint i = 0; i < count; i++)
            {
                var device = devices[i];
                if (LibUsb.Descriptor(device, descriptor) < 0) continue;
                var data = new ReadOnlySpan<byte>(descriptor, 18);
                ushort vendor = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
                ushort product = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
                if (!DomesdayUsb.IsRuntimeDevice(vendor, product)) continue;
                int depth = LibUsb.Ports(device, ports, 8);
                string port = depth is > 0 and <= 8 ? Convert.ToHexString(new ReadOnlySpan<byte>(ports, depth))
                    : $"address-{LibUsb.Address(device)}";
                string id = $"usb:{LibUsb.Bus(device)}:{port}:{vendor:X4}:{product:X4}";
                if (visit(new(id, "Domesday Duplicator", vendor, product, "libusb"), device)) break;
            }
        }
        finally { LibUsb.FreeDevices(devices, 1); }
    }

    internal static LibUsbDevice Open(string path)
    {
        LibUsb.Check(LibUsb.Init(out var ctx), "Initialize libusb");
        nint opened = 0;
        try
        {
            Visit(ctx, (device, raw) =>
            {
                if (device.InstanceId != path) return false;
                LibUsb.Check(LibUsb.Open(raw, out opened), "Open Domesday Duplicator");
                return true;
            });
            if (opened == 0) throw new IOException("The selected Domesday Duplicator is no longer present.");
            return new(ctx, opened);
        }
        catch
        {
            if (opened != 0) LibUsb.Close(opened);
            LibUsb.Exit(ctx);
            throw;
        }
    }

    public override (ushort UsbVersion, ushort Vendor, ushort Product, ushort Release, byte ProductStringIndex) ReadDeviceDescriptor()
    {
        byte* raw = stackalloc byte[18];
        LibUsb.Check(LibUsb.Descriptor(LibUsb.GetDevice(handle), raw), "Read device descriptor");
        var data = new ReadOnlySpan<byte>(raw, 18);
        return (BinaryPrimitives.ReadUInt16LittleEndian(data[2..]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[10..]), BinaryPrimitives.ReadUInt16LittleEndian(data[12..]), data[15]);
    }

    public override string? ReadProductString(byte index)
    {
        byte* bytes = stackalloc byte[256];
        int length = index == 0 ? 0 : LibUsb.GetString(handle, index, bytes, 256);
        return length > 0 ? System.Text.Encoding.ASCII.GetString(bytes, length) : null;
    }

    private List<RfUsbEndpoint> Endpoints(out HashSet<byte> fixedInterfaces)
    {
        LibUsb.Check(LibUsb.Config(LibUsb.GetDevice(handle), out var config), "Read USB configuration");
        var endpoints = new List<RfUsbEndpoint>();
        fixedInterfaces = [];
        try
        {
            for (int i = 0; i < config->InterfaceCount; i++)
            {
                var iface = config->Interfaces[i];
                if (iface.Count == 1) fixedInterfaces.Add(iface.Alternates[0].Number);
                for (int a = 0; a < iface.Count; a++)
                {
                    var alt = iface.Alternates[a];
                    for (int e = 0; e < alt.EndpointCount; e++)
                    {
                        var ep = alt.Endpoints[e];
                        if ((ep.Attributes & 3) == 2 && (ep.Address & 128) != 0 && ep.MaximumPacketSize != 0)
                            endpoints.Add(new(alt.Number, alt.Setting, ep.Address, ep.MaximumPacketSize));
                    }
                }
            }
        }
        finally { LibUsb.FreeConfig(config); }
        return endpoints;
    }

    private void Claim(RfUsbEndpoint endpoint, HashSet<byte> fixedInterfaces)
    {
        LibUsb.Check(LibUsb.Claim(handle, endpoint.InterfaceNumber), "Claim USB interface");
        claimed = endpoint.InterfaceNumber;
        // A single-setting interface can legitimately stall GET_INTERFACE.
        if (fixedInterfaces.Contains(endpoint.InterfaceNumber)) return;
        byte active = 0;
        int read = LibUsb.Control(handle, 0x81, 10, 0, (ushort)claimed, &active, 1, controlTimeout);
        if (read != 1) throw new LibUsbException("Read active alternate setting", read);
        if (active != endpoint.AlternateSetting)
        {
            LibUsb.Check(LibUsb.AlternateSetting(handle, claimed, endpoint.AlternateSetting), "Select USB alternate setting");
            originalAlternate = active;
        }
    }

    public override IReadOnlyList<RfUsbEndpoint> ReadBulkInEndpoints()
    {
        var all = Endpoints(out var fixedInterfaces);
        if (DomesdayUsb.SelectStreamEndpoint(RfUsbFirmware.ProtocolV1, all) is { } endpoint) Claim(endpoint, fixedInterfaces);
        return all;
    }

    public override RfUsbEndpoint SelectLegacyEndpoint()
    {
        var selected = DomesdayUsb.SelectStreamEndpoint(RfUsbFirmware.Legacy, Endpoints(out var fixedInterfaces))
            ?? throw new InvalidDataException("No legacy bulk IN endpoint found.");
        Claim(selected, fixedInterfaces);
        return selected;
    }

    public override void RestoreAlternate()
    {
        if (originalAlternate is int previous)
        {
            LibUsb.Check(LibUsb.AlternateSetting(handle, claimed, previous), "Restore alternate setting");
            originalAlternate = null;
        }
        if (claimed >= 0)
        {
            LibUsb.Check(LibUsb.Release(handle, claimed), "Release USB interface");
            claimed = -1;
        }
    }

    public override void ClearLegacyHalt(byte endpoint) => LibUsb.Check(LibUsb.ClearHalt(handle, endpoint), "Clear legacy halt");
    public override uint ReadMaximumTransferSize(byte endpoint) => 256 * 1024;
    public override void SetControlTimeout(uint milliseconds) => controlTimeout = milliseconds;
    public override uint ReadVendorControl(byte request, Span<byte> buffer, string operation, ushort value = 0)
    {
        fixed (byte* bytes = buffer)
            return (uint)LibUsb.Check(LibUsb.Control(handle, 0xc0, request, value, 0, bytes, checked((ushort)buffer.Length), controlTimeout), operation);
    }

    public override void Command(byte request, ushort value) =>
        LibUsb.Check(LibUsb.Control(handle, 0x40, request, value, 0, null, 0, controlTimeout), "Write device command");

    protected override void PrepareBulk(byte endpoint) { }
    protected override IUsbReadRequest CreateRequest(int size, bool control) => new Request(context, handle, size, control);

    public override void Dispose()
    {
        if (HasUnreapedRequests) return;
        LibUsb.Close(handle);
        LibUsb.Exit(context);
    }

    private sealed class Request : IUsbReadRequest
    {
        private readonly nint context;
        private readonly LibUsb.Transfer* transfer;
        private readonly int[] ready = GC.AllocateArray<int>(1, pinned: true);
        private readonly byte[] storage;
        public byte[] Buffer { get; }
        public bool Pending { get; private set; }

        public Request(nint context, nint handle, int size, bool control)
        {
            this.context = context;
            Buffer = GC.AllocateArray<byte>(size, pinned: true);
            storage = control ? GC.AllocateArray<byte>(8 + size, pinned: true) : Buffer;
            transfer = LibUsb.Alloc(0);
            if (transfer == null) throw new OutOfMemoryException();
            if (control)
            {
                storage[0] = 0xc0;
                storage[1] = 0xb7;
                storage[2] = 0x40;
                BinaryPrimitives.WriteUInt16LittleEndian(storage.AsSpan(6), checked((ushort)size));
            }
            transfer->Handle = handle;
            transfer->Type = (byte)(control ? 0 : 2);
            transfer->Length = storage.Length;
            transfer->Timeout = control ? 1000u : 0;
            transfer->Buffer = (byte*)Unsafe.AsPointer(ref storage[0]);
            transfer->UserData = (nint)Unsafe.AsPointer(ref ready[0]);
            transfer->Callback = &OnCompleted;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void OnCompleted(LibUsb.Transfer* completed) => *(int*)completed->UserData = 1;

        public void Submit(byte endpoint)
        {
            if (Pending) throw new IOException("USB transfer is still in flight.");
            transfer->Endpoint = endpoint;
            ready[0] = 0;
            LibUsb.Check(LibUsb.Submit(transfer), "Submit USB transfer");
            Pending = true;
        }

        public bool Wait(int milliseconds)
        {
            long deadline = Environment.TickCount64 + milliseconds;
            while (ready[0] == 0)
            {
                var remaining = Math.Max(0, deadline - Environment.TickCount64);
                LibUsb.Timeval timeout = new() { Seconds = (nint)(remaining / 1000), Microseconds = (nint)(remaining % 1000 * 1000) };
                int result = LibUsb.Events(context, &timeout, (int*)transfer->UserData);
                if (result != -10) LibUsb.Check(result, "Handle USB events");
                if (Environment.TickCount64 >= deadline) break;
            }
            return ready[0] != 0;
        }

        public int? Complete()
        {
            if (!Pending || !Wait(0)) return null;
            Pending = false;
            if (transfer->Status != 0) throw new LibUsbException("Complete USB transfer (transfer status)", transfer->Status);
            int count = transfer->ActualLength;
            if (transfer->Type == 0 && count >= 0 && count <= Buffer.Length)
                storage.AsSpan(8, count).CopyTo(Buffer);
            return count;
        }

        public void Cancel()
        {
            if (!Pending || ready[0] != 0) return;
            int result = LibUsb.Cancel(transfer);
            if (result != -5) LibUsb.Check(result, "Cancel USB transfer");
        }

        public void Reap(long deadline)
        {
            if (!Pending) return;
            if (!Wait((int)Math.Clamp(deadline - Environment.TickCount64, 0, 1000)))
                throw new IOException("USB cancellation did not complete before the shared deadline.");
            Pending = false;
        }

        public void Dispose() => LibUsb.Free(transfer);
    }
}
