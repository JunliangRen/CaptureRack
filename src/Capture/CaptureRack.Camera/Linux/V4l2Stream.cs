using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CaptureRack.Core;
using Microsoft.Win32.SafeHandles;
using static CaptureRack.Camera.Linux.V4l2Io;

namespace CaptureRack.Camera.Linux;

public sealed record CameraPlaneFormat(uint BytesPerLine, uint ImageSize);
public sealed record CameraStreamFormat(CameraSize Size, uint FourCc, uint Field, FrameInterval? Interval,
    IReadOnlyList<CameraPlaneFormat> Planes)
{
    internal uint ColorSpace { get; init; }
    internal uint Quantization { get; init; }
}

// Samples and plane lengths are borrowed only until the callback returns.
public delegate void CameraFrameHandler(CaptureSample sample, ReadOnlySpan<int> planeLengths,
    uint sequence, uint flags, uint field);

[SupportedOSPlatform("linux")]
public static unsafe partial class V4l2Stream
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct RequestBuffers { internal uint Count, Type, Memory, Capabilities, FlagsAndPadding; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Buffer
    {
        internal uint Index, Type, BytesUsed, Flags, Field;
        internal long Seconds, Microseconds;
        internal Bytes16 Timecode;
        internal uint Sequence, Memory;
        internal nuint Location;
        internal uint Length, Reserved, RequestFd;
    }

    [InlineArray(11)] internal struct Reserved11 { private uint value; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Plane
    {
        internal uint BytesUsed, Length;
        internal nuint Location;
        internal uint DataOffset;
        internal Reserved11 Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { internal int Fd; internal short Events, Returned; }

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int Poll(ref PollFd fd, nuint count, int milliseconds);
    [LibraryImport("libc", EntryPoint = "mmap", SetLastError = true)]
    private static partial nint Map(nint address, nuint length, int protection, int flags, SafeFileHandle fd, long offset);
    [LibraryImport("libc", EntryPoint = "munmap", SetLastError = true)]
    private static partial int Unmap(nint address, nuint length);

    private readonly record struct Mapping(nint Address, int Length);

    /// <summary>Owns the device and its MMAP buffers for one synchronous start-to-stop capture.</summary>
    public static void Run(string path, CameraMode mode, Action<CameraStreamFormat> negotiated,
        CameraFrameHandler receive, CancellationToken cancellation) => Run(path, mode, negotiated, receive, cancellation, null);

    internal static void Run(string path, CameraMode mode, Action<CameraStreamFormat> negotiated,
        CameraFrameHandler receive, CancellationToken cancellation, long? hostOrigin, Action<CameraPropertyAccess>? controlsReady = null)
    {
        if (IntPtr.Size != 8 || !BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
        uint type = mode.Format.BufferType;
        if (type is not (1 or 9)) throw new ArgumentOutOfRangeException(nameof(mode));
        cancellation.ThrowIfCancellationRequested();
        using var fd = OpenNode(path, writable: true);
        Capability info = default;
        Call(fd, Request<Capability>(0, readOnly: true), ref info);
        uint flags = (info.Capabilities & 0x80000000) != 0 ? info.DeviceCaps : info.Capabilities;
        uint captureFlag = type == 9 ? 0x1000u : 1u;
        if ((flags & 0x04000000) == 0 || (V4l2Camera.CaptureCapabilities(info.Capabilities, info.DeviceCaps) & captureFlag) == 0)
            throw new NotSupportedException("The device no longer offers the selected V4L2 streaming capture interface.");
        if (mode.Input is { } input) V4l2Camera.SelectInput(fd, input.Index);
        var format = Configure(fd, mode, (flags & 0x00200000) != 0);
        var req = new RequestBuffers { Type = type, Memory = 1, Count = 4 };
        Call(fd, Request<RequestBuffers>(8), ref req);
        if (req.Count is 0 or > 32) throw new InvalidDataException($"Invalid V4L2 buffer count {req.Count}.");
        var maps = new Mapping[req.Count, format.Planes.Count];
        Span<Plane> planes = stackalloc Plane[format.Planes.Count];
        bool started = false;
        Exception? captureError = null;
        try
        {
            fixed (Plane* planePointer = planes)
            {
                for (uint index = 0; index < req.Count; index++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var buffer = Descriptor(type, index, planes, planePointer);
                    Call(fd, Request<Buffer>(9), ref buffer);
                    if (type == 9 && buffer.Length != planes.Length) throw new InvalidDataException("Invalid V4L2 plane count.");
                    for (int p = 0; p < planes.Length; p++)
                    {
                        int length = checked((int)(type == 9 ? planes[p].Length : buffer.Length));
                        if (length == 0) throw new InvalidDataException("Empty V4L2 mapping.");
                        uint offset = checked((uint)(type == 9 ? planes[p].Location : buffer.Location));
                        var address = Map(0, (nuint)length, 3, 1, fd, offset);
                        if (address == -1) throw new Win32Exception(Marshal.GetLastPInvokeError());
                        maps[index, p] = new(address, length);
                    }
                    Call(fd, Request<Buffer>(15), ref buffer);
                }
                Call(fd, StreamCommand(18), ref type);
                started = true;
                controlsReady?.Invoke((change, token) => V4l2Controls.Access(fd, change, token));
                negotiated(format);
                Pump(fd, type, maps, planes, planePointer, receive, hostOrigin,
                    CameraVideoStream.AllowsReorderedPictures(format.FourCc, apple: false), cancellation);
            }
        }
        catch (Exception error) { captureError = error; throw; }
        finally
        {
            Exception? cleanupError = null;
            try
            {
                if (started) Call(fd, StreamCommand(19), ref type);
            }
            catch (Exception error) { cleanupError = error; }
            // Close first so the driver stops DMA even if STREAMOFF failed.
            fd.Dispose();
            foreach (var map in maps)
            {
                if (map.Length != 0 && Unmap(map.Address, (nuint)map.Length) != 0)
                    cleanupError ??= new Win32Exception(Marshal.GetLastPInvokeError());
            }
            if (captureError == null && cleanupError != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cleanupError);
        }
    }

    private static CameraStreamFormat Configure(SafeFileHandle fd, CameraMode mode, bool extendedPixelFormat)
    {
        var fmt = new ActiveFormat { Type = mode.Format.BufferType };
        Call(fd, Request<ActiveFormat>(4), ref fmt);
        var size = mode.Size ?? new CameraSize(fmt.Width, fmt.Height);
        fmt = new ActiveFormat
        {
            Type = mode.Format.BufferType,
            Width = size.Width,
            Height = size.Height,
            PixelFormat = mode.Format.FourCc
        };
        const uint pixelFormatMagic = 0xfeedcafe;
        if (fmt.Type == 1 && extendedPixelFormat) fmt.Remaining[4] = pixelFormatMagic;
        Call(fd, Request<ActiveFormat>(5), ref fmt);
        var parm = new StreamParameters { Type = fmt.Type };
        FrameInterval? interval = null;
        if (Read(fd, 21, ref parm) && (parm.Capabilities & 0x1000) != 0)
        {
            if (mode.Interval is { } requested)
            {
                parm.Numerator = requested.Numerator;
                parm.Denominator = requested.Denominator;
                Call(fd, Request<StreamParameters>(22), ref parm);
            }
            if (parm.Numerator != 0 && parm.Denominator != 0) interval = new(parm.Numerator, parm.Denominator);
        }
        int count = fmt.Type == 9 ? (byte)fmt.Remaining[42] : 1;
        if (count is < 1 or > 8 || fmt.Width == 0 || fmt.Height == 0)
            throw new InvalidDataException("Driver returned an invalid V4L2 capture format.");
        var planes = new CameraPlaneFormat[count];
        for (int p = 0; p < count; p++)
            planes[p] = fmt.Type == 9 ? new(fmt.Remaining[3 + 5 * p], fmt.Remaining[2 + 5 * p]) :
                new(fmt.Remaining[1], fmt.Remaining[2]);
        return new(new(fmt.Width, fmt.Height), fmt.PixelFormat, fmt.Remaining[0], interval, planes)
        {
            ColorSpace = fmt.Type == 9 ? fmt.Remaining[1] : fmt.Remaining[3],
            Quantization = fmt.Type == 9 ? fmt.Remaining[42] >> 24 :
                extendedPixelFormat && fmt.Remaining[4] == pixelFormatMagic ? fmt.Remaining[7] : 0
        };
    }

    private static void Pump(SafeFileHandle fd, uint type, Mapping[,] maps, Span<Plane> planes, Plane* pointer,
        CameraFrameHandler receive, long? hostOrigin, bool allowsReordering, CancellationToken cancellation)
    {
        var poll = new PollFd { Fd = fd.DangerousGetHandle().ToInt32(), Events = 1 };
        Span<int> lengths = stackalloc int[planes.Length];
        byte[] joined = [];
        uint? previous = null;
        long? origin = null;
        long? previousTime = null;
        while (!cancellation.IsCancellationRequested)
        {
            int ready = Poll(ref poll, 1, 50);
            if (ready < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == 4) continue;
                throw new Win32Exception(error);
            }
            if (ready == 0) continue;
            if ((poll.Returned & (8 | 16 | 32)) != 0) throw new IOException($"V4L2 poll returned 0x{poll.Returned:X}.");
            if ((poll.Returned & 1) == 0) continue;
            var buffer = Descriptor(type, 0, planes, pointer);
            if (!Call(fd, Request<Buffer>(17), ref buffer, allowAgain: true)) continue;
            if (buffer.Index >= maps.GetLength(0) || (type == 9 && buffer.Length != planes.Length))
                throw new InvalidDataException("Driver dequeued an unknown V4L2 buffer.");
            int total = 0;
            for (int p = 0; p < planes.Length; p++)
            {
                uint used = type == 9 ? planes[p].BytesUsed : buffer.BytesUsed;
                uint offset = type == 9 ? planes[p].DataOffset : 0;
                if (used > maps[buffer.Index, p].Length || offset > used)
                    throw new InvalidDataException("V4L2 payload exceeds its mapped plane.");
                lengths[p] = (int)(used - offset);
                total = checked(total + lengths[p]);
            }
            if (planes.Length > 1 && joined.Length < total) joined = new byte[total];
            ReadOnlySpan<byte> payload = default;
            int written = 0;
            for (int p = 0; p < planes.Length; p++)
            {
                int offset = type == 9 ? (int)planes[p].DataOffset : 0;
                var plane = new ReadOnlySpan<byte>((byte*)maps[buffer.Index, p].Address + offset, lengths[p]);
                if (planes.Length == 1) payload = plane;
                else { plane.CopyTo(joined.AsSpan(written)); written += plane.Length; }
            }
            if (planes.Length > 1) payload = joined.AsSpan(0, total);
            long time = checked(buffer.Seconds * TimeSpan.TicksPerSecond + buffer.Microseconds * 10);
            // Linux Stopwatch and V4L2 monotonic timestamps use CLOCK_MONOTONIC. Other timestamp
            // domains keep their relative driver cadence, anchored to arrival of the first buffer.
            origin ??= hostOrigin is not long host ? time
                : (buffer.Flags & 0xe000) == 0x2000 ? Stopwatch.GetElapsedTime(0, host).Ticks
                : time - Stopwatch.GetElapsedTime(host).Ticks;
            bool gap = (previous.HasValue && buffer.Sequence != unchecked(previous.Value + 1)) ||
                (buffer.Flags & 0x40) != 0 || (!allowsReordering && time < previousTime);
            receive(new CaptureSample(payload, gap, TimeSpan.FromTicks(checked(time - origin.Value))) { FrameSequence = buffer.Sequence },
                lengths, buffer.Sequence, buffer.Flags, buffer.Field);
            previous = buffer.Sequence;
            previousTime = time;
            Call(fd, Request<Buffer>(15), ref buffer);
        }
    }

    private static Buffer Descriptor(uint type, uint index, Span<Plane> planes, Plane* pointer)
    {
        planes.Clear();
        return new Buffer
        {
            Index = index,
            Type = type,
            Memory = 1,
            Length = type == 9 ? (uint)planes.Length : 0,
            Location = type == 9 ? (nuint)pointer : 0
        };
    }

    private static uint StreamCommand(uint number) => 0x40045600u | number;

    private static bool Call<T>(SafeFileHandle fd, uint command, ref T value, bool allowAgain = false) where T : unmanaged
    {
        fixed (T* data = &value)
        {
            while (Ioctl(fd, command, data) < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == 4) continue;
                if (allowAgain && error == 11) return false;
                throw new IOException($"V4L2 ioctl 0x{command:X8}: {new Win32Exception(error).Message}", new Win32Exception(error));
            }
        }
        return true;
    }
}
