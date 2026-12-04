using System.Runtime.InteropServices;
using CaptureRack.Core;
using CaptureRack.DirectShow.Windows.FireWire.MsTape;

namespace CaptureRack.FireWire;

public sealed partial class LinuxFireWireSession : FireWireReceiveSession
{
    private readonly TaskCompletionSource<bool> dv = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<bool> NegotiatedDv => dv.Task;

    public static IReadOnlyList<FireWireDevice> ListDevices() => ListDevices("/sys/bus/firewire/devices");

    internal static IReadOnlyList<FireWireDevice> ListDevices(string sysfs)
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(sysfs) ||
            !Directory.EnumerateDirectories(sysfs, "fw*").Any())
            return [];
        return [.. ListAttachedDevices().Select(device => WithDeviceNames(device, sysfs))];
    }

    private static FireWireDevice WithDeviceNames(FireWireDevice device, string sysfs)
    {
        foreach (var node in Directory.EnumerateDirectories(sysfs, "fw*"))
        {
            var name = Path.GetFileName(node);
            if (name.Contains('.') || !SameDeck()) continue;
            string vendor = Attribute(node, "vendor_name");
            string model = Attribute(node, "model_name");
            foreach (var unit in Directory.EnumerateDirectories(sysfs, name + ".*"))
            {
                // Match an AV/C unit on composite devices before taking its model.
                if (Attribute(unit, "specifier_id") != "0x00a02d" || Attribute(unit, "version") != "0x010001")
                    continue;
                if (vendor.Length == 0) vendor = Attribute(unit, "vendor_name");
                if (model.Length == 0) model = Attribute(unit, "model_name");
                break;
            }
            if (!SameDeck()) continue;
            return device with { Vendor = vendor, Model = model, DevicePath = "/dev/" + name };

            bool SameDeck() => string.Equals(Attribute(node, "guid"), "0x" + device.Id["ieee1394:".Length..], StringComparison.OrdinalIgnoreCase);
        }
        return device;

        static string Attribute(string directory, string attribute)
        {
            try { return File.ReadAllText(Path.Combine(directory, attribute)).Trim().TrimEnd('\0'); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
        }
    }

    internal static IReadOnlyList<FireWireDevice> ListAttachedDevices()
    {
        var devices = new List<FireWireDevice>();
        VisitDecks((_, _, _, guid) =>
        {
            string id = $"ieee1394:{guid:x16}";
            devices.Add(new(id, $"AV/C Tape ({guid:x16})", "", "", id) { DetectFormatFromStream = true });
            return false;
        }, CancellationToken.None);
        return devices;
    }

    public override void Run(string deviceId, CaptureSampleHandler? preview, CancellationToken stop,
        Action? streamChanged = null, string? simulationFfmpeg = null)
    {
        try { base.Run(deviceId, preview, stop, streamChanged, simulationFfmpeg); }
        finally { dv.TrySetCanceled(); }
    }

    protected override void ReadSource(string deviceId, CaptureSampleHandler receive, Action<string> failure,
        string? simulationFfmpeg, CancellationToken stop)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException();
        bool found = VisitDecks((port, handle, node, guid) =>
        {
            if (!deviceId.Equals($"ieee1394:{guid:x16}", StringComparison.OrdinalIgnoreCase))
                return false;
            var parser = new Iec61883Receiver(format =>
            {
                SetFormat(format);
                dv.TrySetResult(format.IsDv);
            }, receive);
            using var statusStop = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var statusToken = statusStop.Token;
            var poller = Task.Run(() => PollTransport(port, node, guid, statusToken), CancellationToken.None);
            try { ReceiveFromDeck(handle, node, guid, parser, failure, stop); }
            finally
            {
                statusStop.Cancel();
                poller.GetAwaiter().GetResult();
            }
            return true;
        }, stop);
        if (!found)
            throw new IOException("Selected FireWire tape device is no longer available.");
    }

    private static bool VisitDecks(Func<int, nint, ushort, ulong, bool> visit, CancellationToken stop)
    {
        nint probe = Native.raw1394_new_handle();
        if (probe == 0)
            throw new IOException("Cannot access the Linux FireWire controller. Check /dev/fw* permissions.");
        int ports;
        try { ports = Native.raw1394_get_port_info(probe, 0, 0); }
        finally { Native.raw1394_destroy_handle(probe); }
        if (ports < 0)
            throw new IOException("Cannot enumerate Linux FireWire ports.");
        for (int port = 0; port < ports; port++)
        {
            nint handle = Native.raw1394_new_handle_on_port(port);
            if (handle == 0) continue;
            try
            {
                var local = Native.raw1394_get_local_id(handle);
                var generation = Native.raw1394_get_generation(handle);
                int count = Native.raw1394_get_nodecount(handle);
                for (int index = 0; index < count; index++)
                {
                    stop.ThrowIfCancellationRequested();
                    ushort node = (ushort)((local & 0xffc0) | index);
                    if (node == local || Native.avc1394_check_subunit_type(handle, node, 4 << 19) != 1)
                        continue;
                    ulong guid = Native.rom1394_get_guid(handle, node);
                    if (generation != Native.raw1394_get_generation(handle))
                        throw new IOException("FireWire bus changed during device discovery.");
                    if (guid is not (0 or ulong.MaxValue) && visit(port, handle, node, guid))
                        return true;
                }
            }
            finally { Native.raw1394_destroy_handle(handle); }
        }
        return false;
    }

    private static unsafe void ReceiveFromDeck(nint handle, ushort node, ulong guid, Iec61883Receiver parser, Action<string> failure,
        CancellationToken stop)
    {
        uint generation = Native.raw1394_get_generation(handle);
        if (Native.rom1394_get_guid(handle, node) != guid || generation != Native.raw1394_get_generation(handle))
            throw new IOException("FireWire tape device changed before connection.");
        ushort local = Native.raw1394_get_local_id(handle);
        int outputPlug = -1, inputPlug = -1, bandwidth = 1;
        int channel = Native.iec61883_cmp_connect(handle, node, ref outputPlug, local, ref inputPlug, ref bandwidth);
        if (channel < 0)
            throw new IOException("Cannot connect the selected FireWire tape output.");
        bool finished = false;
        Exception? inputError = null;
        Native.Receive callback = (_, data, length, _, _, _, _, dropped) =>
        {
            if (stop.IsCancellationRequested || inputError is not null) return 3;
            try
            {
                if (Native.raw1394_get_generation(handle) != generation)
                    throw new IOException("FireWire bus was reset.");
                parser.Feed(new ReadOnlySpan<byte>(data, checked((int)length)), dropped);
                return 0;
            }
            catch (Exception error)
            {
                inputError = error;
                return 3; // RAW1394_ISO_STOP
            }
        };
        try
        {
            if (Native.raw1394_get_generation(handle) != generation)
                throw new IOException("FireWire bus was reset during connection.");
            if (Native.raw1394_iso_recv_init(handle, Marshal.GetFunctionPointerForDelegate(callback), 1024, 4096, (byte)channel, 2, 16) < 0)
                throw new IOException("Cannot initialize the FireWire receive buffer.");
            try
            {
                if (Native.raw1394_iso_recv_start(handle, -1, 1 << 1, 0) < 0)
                    throw new IOException("Cannot start FireWire reception.");
                var fd = new PollFd { Fd = Native.raw1394_get_fd(handle), Events = 1 };
                if (fd.Fd < 0) throw new IOException("Cannot poll the FireWire controller.");
                while (!stop.IsCancellationRequested)
                {
                    int ready = Native.poll(ref fd, 1, 50);
                    if (ready < 0 && Marshal.GetLastPInvokeError() == 4) continue; // EINTR
                    if (ready < 0 || (fd.Returned & (8 | 16 | 32)) != 0)
                        throw new IOException("Lost the FireWire controller connection.");
                    if (ready == 0) continue;
                    int result = Native.raw1394_loop_iterate(handle);
                    if (inputError is not null) throw new IOException(inputError.Message, inputError);
                    if (result < 0 || Native.raw1394_get_generation(handle) != generation)
                        throw new IOException("FireWire input was interrupted or the bus was reset.");
                }
            }
            finally { Native.raw1394_iso_shutdown(handle); }
            finished = true;
        }
        finally
        {
            GC.KeepAlive(callback);
            if (generation == Native.raw1394_get_generation(handle) &&
                Native.iec61883_cmp_disconnect(handle, node, outputPlug, local, inputPlug, (uint)channel, (uint)bandwidth) < 0 && finished)
                failure("Could not disconnect the FireWire tape output.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Returned;
    }

    private static partial class Native
    {
        private const string Raw = "libraw1394.so.11";
        private const string Cmp = "libiec61883.so.0";
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal unsafe delegate int FcpHandler(nint handle, ushort node, int response, nuint length, byte* bytes);
        [LibraryImport(Raw)] internal static partial nint raw1394_set_fcp_handler(nint handle, nint handler);
        [LibraryImport(Raw, SetLastError = true)] internal static partial int raw1394_start_fcp_listen(nint handle);
        [LibraryImport(Raw)] internal static partial int raw1394_stop_fcp_listen(nint handle);
        [LibraryImport(Raw, SetLastError = true)]
        internal static unsafe partial int raw1394_write(nint handle,
            ushort node, ulong address, nuint length, uint* data);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal unsafe delegate int Receive(nint handle, byte* data, uint length, byte channel, byte tag, byte sy, uint cycle, uint dropped);
        [LibraryImport(Raw)] internal static partial nint raw1394_new_handle();
        [LibraryImport(Raw)] internal static partial void raw1394_destroy_handle(nint handle);
        [LibraryImport(Raw)] internal static partial nint raw1394_new_handle_on_port(int port);
        [LibraryImport(Raw)] internal static partial int raw1394_get_port_info(nint handle, nint info, int max);
        [LibraryImport(Raw)] internal static partial int raw1394_get_nodecount(nint handle);
        [LibraryImport(Raw)] internal static partial ushort raw1394_get_local_id(nint handle);
        [LibraryImport(Raw)] internal static partial uint raw1394_get_generation(nint handle);
        [LibraryImport(Raw)] internal static partial int raw1394_get_fd(nint handle);
        [LibraryImport(Raw)] internal static partial int raw1394_loop_iterate(nint handle);
        [LibraryImport(Raw)] internal static partial int raw1394_iso_recv_init(nint handle, nint callback, uint packets, uint size, byte channel, int mode, int interval);
        [LibraryImport(Raw)] internal static partial int raw1394_iso_recv_start(nint handle, int cycle, int tags, int sync);
        [LibraryImport(Raw)] internal static partial void raw1394_iso_shutdown(nint handle);
        [LibraryImport("libavc1394.so.0")] internal static partial int avc1394_check_subunit_type(nint handle, ushort node, int type);
        [LibraryImport("librom1394.so.0")] internal static partial ulong rom1394_get_guid(nint handle, ushort node);
        [LibraryImport(Cmp)] internal static partial int iec61883_cmp_connect(nint handle, ushort output, ref int outputPlug, ushort input, ref int inputPlug, ref int bandwidth);
        [LibraryImport(Cmp)] internal static partial int iec61883_cmp_disconnect(nint handle, ushort output, int outputPlug, ushort input, int inputPlug, uint channel, uint bandwidth);
        [LibraryImport("libc", SetLastError = true)] internal static partial int poll(ref PollFd fd, nuint count, int milliseconds);
    }
}
