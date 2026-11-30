using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace CaptureRack.Audio;

internal sealed partial class CoreAudioSpeakerBackend : ISpeakerBackend
{
    private const string Hardware = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const string Queues = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint SystemObject = 1;
    private const uint Utf8 = 0x08000100;
    private static readonly Address Devices = new("dev#");
    private static readonly Address OutputStreams = new("stm#", "outp");
    private static readonly Address DefaultOutput = new("dOut");
    private static readonly Address DeviceUid = new("uid ");
    private static readonly Address DeviceName = new("lnam");
    private static readonly Address IsAlive = new("livn");
    private static readonly uint QueueDevice = FourCc("aqcd");

    public IReadOnlyList<PlaybackDevice> ListDevices()
    {
        var result = new List<PlaybackDevice>();
        foreach (var device in OutputDevices())
        {
            try
            {
                result.Add(new PlaybackDevice(ReadString(device, DeviceUid), ReadString(device, DeviceName)));
            }
            catch (IOException) { } // A device may disappear between the list and its name/UID queries.
        }
        return result;
    }

    private static unsafe uint[] OutputDevices()
    {
        Check(AudioObjectGetPropertyDataSize(SystemObject, in Devices, 0, 0, out var size));
        var devices = new uint[size / sizeof(uint)];
        if (devices.Length == 0)
            return [];
        fixed (uint* data = devices)
            Check(AudioObjectGetPropertyData(SystemObject, in Devices, 0, 0, ref size, (nint)data));
        return [.. devices.Take(checked((int)size / sizeof(uint))).Where(device =>
            AudioObjectGetPropertyDataSize(device, in OutputStreams, 0, 0, out var bytes) == 0 && bytes > 0)];
    }

    private static unsafe string ReadString(uint device, Address address)
    {
        nint value = 0;
        uint size = (uint)sizeof(nint);
        Check(AudioObjectGetPropertyData(device, in address, 0, 0, ref size, (nint)(&value)));
        if (value == 0)
            throw new IOException("Core Audio returned an empty device property.");
        try
        {
            var count = checked((int)CFStringGetMaximumSizeForEncoding(CFStringGetLength(value), Utf8) + 1);
            var bytes = new byte[count];
            fixed (byte* text = bytes)
                if (CFStringGetCString(value, (nint)text, count, Utf8) == 0)
                    throw new IOException("Could not read a Core Audio device string.");
            return Encoding.UTF8.GetString(bytes.AsSpan(0, Array.IndexOf(bytes, (byte)0)));
        }
        finally { CFRelease(value); }
    }

    private static unsafe uint ReadNumber(uint device, Address property)
    {
        uint number = 0, size = sizeof(uint);
        Check(AudioObjectGetPropertyData(device, in property, 0, 0, ref size, (nint)(&number)));
        return number;
    }

    public unsafe void Render(SpeakerPlaybackSession session, string deviceId, int sampleRate, CancellationToken cancellation)
    {
        var device = deviceId.Length == 0 ? ReadNumber(SystemObject, DefaultOutput) :
            OutputDevices().FirstOrDefault(id =>
            {
                try { return ReadString(id, DeviceUid) == deviceId; }
                catch (IOException) { return false; }
            });
        if (device == 0 || ReadNumber(device, IsAlive) == 0)
            throw new IOException("The selected Core Audio output is unavailable.");

        var uid = ReadString(device, DeviceUid);
        var format = new StreamDescription
        {
            Rate = sampleRate,
            Format = FourCc("lpcm"),
            Flags = 4 | 8, // signed, packed, native endian
            BytesPerPacket = 4,
            FramesPerPacket = 1,
            BytesPerFrame = 4,
            Channels = 2,
            Bits = 16
        };
        var callback = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&BufferReturned;
        Check(AudioQueueNewOutput(in format, callback, 0, 0, 0, 0, out var queue));
        try
        {
            var nativeUid = CFStringCreateWithCString(0, uid, Utf8);
            if (nativeUid == 0)
                throw new IOException("Could not select the Core Audio device.");
            try { Check(AudioQueueSetProperty(queue, QueueDevice, (nint)(&nativeUid), (uint)sizeof(nint))); }
            finally { CFRelease(nativeUid); }

            var frames = Math.Max(1, sampleRate / 100);
            Span<nint> buffers = stackalloc nint[4];
            for (var i = 0; i < buffers.Length; i++)
            {
                Check(AudioQueueAllocateBuffer(queue, checked((uint)(frames * 4)), out buffers[i]));
                Fill(queue, buffers[i], frames, session);
            }
            var next = 0;
            Check(AudioQueueStart(queue, 0));
            session.MarkPlaying();
            var lastReturn = Environment.TickCount64;
            var nextCheck = lastReturn + 500;
            while (!cancellation.IsCancellationRequested)
            {
                if (Environment.TickCount64 >= nextCheck)
                {
                    if (deviceId.Length == 0 && ReadNumber(SystemObject, DefaultOutput) != device)
                        return;
                    if (ReadNumber(device, IsAlive) == 0)
                        throw new IOException("The Core Audio output disconnected.");
                    if (Environment.TickCount64 - lastReturn > 3000)
                        throw new IOException("The Core Audio output stopped consuming audio.");
                    nextCheck = Environment.TickCount64 + 500;
                }
                while (Volatile.Read(ref ((QueueBuffer*)buffers[next])->UserData) != 0)
                {
                    lastReturn = Environment.TickCount64;
                    Fill(queue, buffers[next], frames, session);
                    next = (next + 1) % buffers.Length;
                }
                cancellation.WaitHandle.WaitOne(4);
            }
        }
        finally
        {
            // Synchronous disposal stops callbacks and owns every allocated AudioQueueBuffer.
            var status = AudioQueueDispose(queue, 1);
            if (status != 0)
                Trace.TraceWarning("Disposing the Core Audio queue returned OSStatus {0}.", status);
        }
    }

    // mUserData is client-owned. The render worker refills returned buffers in original FIFO order.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void BufferReturned(nint user, nint queue, nint buffer) =>
        Volatile.Write(ref ((QueueBuffer*)buffer)->UserData, 1);

    private static unsafe void Fill(nint queue, nint buffer, int frames, SpeakerPlaybackSession session)
    {
        var header = (QueueBuffer*)buffer;
        var target = new Span<byte>((void*)header->Data, checked(frames * 4));
        while (!target.IsEmpty && session.Take(target.Length / 4, out var packet, out _, out _))
        {
            packet.AsSpan().CopyTo(target);
            target = target[packet.Count..];
        }
        target.Clear(); // A starved monitor supplies silence without repeating a previously played buffer.
        Volatile.Write(ref header->UserData, 0);
        header->Size = checked((uint)(frames * 4));
        Check(AudioQueueEnqueueBuffer(queue, buffer, 0, 0));
    }

    private static void Check(int status)
    {
        if (status != 0)
            throw new IOException($"Core Audio returned OSStatus {status}.");
    }

    private static uint FourCc(string code) =>
        (uint)(code[0] << 24 | code[1] << 16 | code[2] << 8 | code[3]);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Address(string selector, string scope = "glob")
    {
        internal readonly uint Selector = FourCc(selector), Scope = FourCc(scope), Element = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamDescription
    {
        internal double Rate;
        internal uint Format, Flags, BytesPerPacket, FramesPerPacket, BytesPerFrame, Channels, Bits, Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueueBuffer { internal uint Capacity; internal nint Data; internal uint Size; internal nint UserData; }

    [LibraryImport(Hardware)] private static partial int AudioObjectGetPropertyDataSize(uint device, in Address property, uint qualifierSize, nint qualifiers, out uint size);
    [LibraryImport(Hardware)] private static partial int AudioObjectGetPropertyData(uint device, in Address property, uint qualifierSize, nint qualifiers, ref uint size, nint data);
    [LibraryImport(Foundation)] private static partial nint CFStringGetLength(nint text);
    [LibraryImport(Foundation)] private static partial nint CFStringGetMaximumSizeForEncoding(nint count, uint encoding);
    [LibraryImport(Foundation)] private static partial byte CFStringGetCString(nint text, nint bytes, nint capacity, uint encoding);
    [LibraryImport(Foundation, StringMarshalling = StringMarshalling.Utf8)] private static partial nint CFStringCreateWithCString(nint allocator, string text, uint encoding);
    [LibraryImport(Foundation)] private static partial void CFRelease(nint value);
    [LibraryImport(Queues)] private static partial int AudioQueueNewOutput(in StreamDescription format, nint callback, nint user, nint runloop, nint mode, uint flags, out nint queue);
    [LibraryImport(Queues)] private static partial int AudioQueueSetProperty(nint queue, uint property, nint data, uint size);
    [LibraryImport(Queues)] private static partial int AudioQueueAllocateBuffer(nint queue, uint bytes, out nint buffer);
    [LibraryImport(Queues)] private static partial int AudioQueueEnqueueBuffer(nint queue, nint buffer, uint descriptions, nint packets);
    [LibraryImport(Queues)] private static partial int AudioQueueStart(nint queue, nint timestamp);
    [LibraryImport(Queues)] private static partial int AudioQueueDispose(nint queue, byte immediate);
}
