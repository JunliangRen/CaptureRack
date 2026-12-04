using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CaptureRack.Camera.Linux;

// Linux UAPI for x86-64 and arm64. These four payloads contain only fixed arrays and __u32 fields.
internal static partial class V4l2Io
{
    [InlineArray(47)] internal struct Words47 { private uint value; }
    [InlineArray(46)] internal struct Words46 { private uint value; }
    [InlineArray(16)] internal struct Bytes16 { private byte value; }
    [InlineArray(32)] internal struct Bytes32 { private byte value; }
    [InlineArray(3)] internal struct Words3 { private uint value; }
    [InlineArray(6)] internal struct Words6 { private uint value; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Capability
    {
        internal Bytes16 Driver;
        internal Bytes32 Card, Bus;
        internal uint Version, Capabilities, DeviceCaps;
        internal Words3 Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VideoInput
    {
        internal uint Index;
        internal Bytes32 Name;
        internal uint Type, AudioSet, Tuner;
        internal ulong Standard;
        internal uint Status, Capabilities;
        internal Words3 Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Format
    {
        internal uint Index, Type, Flags;
        internal Bytes32 Description;
        internal uint PixelFormat, MediaBusCode;
        internal Words3 Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Size
    {
        internal uint Index, PixelFormat, Type;
        internal Words6 Values;
        internal ulong ReservedBytes; // two __u32, with 4-byte alignment
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Interval
    {
        internal uint Index, PixelFormat, Width, Height, Type;
        internal Words6 Values;
        internal ulong ReservedBytes;
    }

    // v4l2_format.fmt is aligned to a pointer on supported 64-bit hosts.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ActiveFormat
    {
        internal uint Type, Padding, Width, Height, PixelFormat;
        internal Words47 Remaining;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct StreamParameters
    {
        internal uint Type, Capabilities, CaptureMode, Numerator, Denominator;
        internal Words46 Remaining;
    }

    internal static string Name(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }

    internal static uint Request<T>(uint number, bool readOnly = false) where T : unmanaged =>
        (readOnly ? 0x80000000u : 0xc0000000u) | ((uint)Unsafe.SizeOf<T>() << 16) | (0x56u << 8) | number;

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    internal static unsafe partial int Ioctl(SafeFileHandle fd, nuint request, void* value);

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, int flags);

    [SupportedOSPlatform("linux")]
    internal static SafeFileHandle OpenNode(string path, bool writable = false)
    {
        int fd;
        do { fd = Open(path, 0x80800 | (writable ? 2 : 0)); } while (fd < 0 && Marshal.GetLastPInvokeError() == 4);
        if (fd < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    internal static unsafe bool Read<T>(SafeFileHandle fd, uint number, ref T value, bool query = false) where T : unmanaged
    {
        int error;
        fixed (T* pointer = &value)
        {
            do
            {
                if (Ioctl(fd, Request<T>(number, query), pointer) >= 0) return true;
                error = Marshal.GetLastPInvokeError();
            } while (error == 4); // EINTR
        }
        if ((!query && error == 22) || error == 25) return false; // End of enumeration or unsupported ioctl.
        throw new Win32Exception(error);
    }
}
