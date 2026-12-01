using System.Runtime.InteropServices;

namespace CaptureRack.SignalCapture;

internal sealed class LibUsbException(string operation, int code) : IOException($"{operation} (libusb {code}).")
{
    public int Code { get; } = code;
}

internal static unsafe partial class LibUsb
{
    private const string Library = "CaptureRack-libusb";
    static LibUsb()
    {
        NativeLibrary.SetDllImportResolver(typeof(LibUsb).Assembly, (name, _, _) =>
        {
            if (name != Library) return 0;
            if (Environment.GetEnvironmentVariable("CAPTURERACK_DOMESDAY_LIBUSB") is { Length: > 0 } configured)
            {
                if (!Path.IsPathFullyQualified(configured)) throw new DllNotFoundException("Specify an absolute libusb path.");
                return NativeLibrary.Load(configured);
            }
            string[] candidates = OperatingSystem.IsMacOS()
                ? ["libusb-1.0.0.dylib", "/opt/homebrew/lib/libusb-1.0.0.dylib", "/usr/local/lib/libusb-1.0.0.dylib"]
                : ["libusb-1.0.so.0"];
            foreach (var path in candidates)
                if (NativeLibrary.TryLoad(path, out var library)) return library;
            throw new DllNotFoundException("Install libusb-1.0 to use the Domesday Duplicator.");
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Configuration
    {
        public byte Length, Type;
        public ushort TotalLength;
        public byte InterfaceCount, Value, StringIndex, Attributes, Power;
        public Interface* Interfaces;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Interface { public Alternate* Alternates; public int Count; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Alternate
    {
        public byte Length, Type, Number, Setting, EndpointCount, Class, Subclass, Protocol, StringIndex;
        public Endpoint* Endpoints;
        public nint Extra;
        public int ExtraLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Endpoint
    {
        public byte Length, Type, Address, Attributes;
        public ushort MaximumPacketSize;
        public byte Interval, Refresh, SynchAddress;
        public nint Extra;
        public int ExtraLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Transfer
    {
        public nint Handle;
        public byte Flags, Endpoint, Type;
        public uint Timeout;
        public int Status, Length, ActualLength;
        public delegate* unmanaged[Cdecl]<Transfer*, void> Callback;
        public nint UserData;
        public byte* Buffer;
        public int IsoPackets;
    }

    // Both supported Unix ABIs occupy two machine words. Darwin pads its 32-bit tv_usec.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Timeval { public nint Seconds, Microseconds; }

    internal static int Check(int result, string operation) =>
        result < 0 ? throw new LibUsbException(operation, result) : result;
    [LibraryImport(Library, EntryPoint = "libusb_init")]
    internal static partial int Init(out nint context);
    [LibraryImport(Library, EntryPoint = "libusb_exit")]
    internal static partial void Exit(nint context);
    [LibraryImport(Library, EntryPoint = "libusb_get_device_list")]
    internal static partial nint GetDevices(nint context, out nint* devices);
    [LibraryImport(Library, EntryPoint = "libusb_free_device_list")]
    internal static partial void FreeDevices(nint* devices, int unref);
    [LibraryImport(Library, EntryPoint = "libusb_get_bus_number")]
    internal static partial byte Bus(nint device);
    [LibraryImport(Library, EntryPoint = "libusb_get_port_numbers")]
    internal static partial int Ports(nint device, byte* ports, int capacity);
    [LibraryImport(Library, EntryPoint = "libusb_get_device_address")]
    internal static partial byte Address(nint device);
    [LibraryImport(Library, EntryPoint = "libusb_get_device_descriptor")]
    internal static partial int Descriptor(nint device, byte* descriptor);
    [LibraryImport(Library, EntryPoint = "libusb_open")]
    internal static partial int Open(nint device, out nint handle);
    [LibraryImport(Library, EntryPoint = "libusb_close")]
    internal static partial void Close(nint handle);
    [LibraryImport(Library, EntryPoint = "libusb_get_device")]
    internal static partial nint GetDevice(nint handle);
    [LibraryImport(Library, EntryPoint = "libusb_get_active_config_descriptor")]
    internal static partial int Config(nint device, out Configuration* config);
    [LibraryImport(Library, EntryPoint = "libusb_free_config_descriptor")]
    internal static partial void FreeConfig(Configuration* config);
    [LibraryImport(Library, EntryPoint = "libusb_get_string_descriptor_ascii")]
    internal static partial int GetString(nint handle, byte index, byte* bytes, int length);
    [LibraryImport(Library, EntryPoint = "libusb_claim_interface")]
    internal static partial int Claim(nint handle, int number);
    [LibraryImport(Library, EntryPoint = "libusb_release_interface")]
    internal static partial int Release(nint handle, int number);
    [LibraryImport(Library, EntryPoint = "libusb_set_interface_alt_setting")]
    internal static partial int AlternateSetting(nint handle, int number, int alternate);
    [LibraryImport(Library, EntryPoint = "libusb_clear_halt")]
    internal static partial int ClearHalt(nint handle, byte endpoint);
    [LibraryImport(Library, EntryPoint = "libusb_control_transfer")]
    internal static partial int Control(nint handle, byte type, byte request, ushort value, ushort index, byte* data, ushort length, uint timeout);
    [LibraryImport(Library, EntryPoint = "libusb_alloc_transfer")]
    internal static partial Transfer* Alloc(int isoPackets);
    [LibraryImport(Library, EntryPoint = "libusb_submit_transfer")]
    internal static partial int Submit(Transfer* transfer);
    [LibraryImport(Library, EntryPoint = "libusb_cancel_transfer")]
    internal static partial int Cancel(Transfer* transfer);
    [LibraryImport(Library, EntryPoint = "libusb_free_transfer")]
    internal static partial void Free(Transfer* transfer);
    [LibraryImport(Library, EntryPoint = "libusb_handle_events_timeout_completed")]
    internal static partial int Events(nint context, Timeval* timeout, int* completed);
}
