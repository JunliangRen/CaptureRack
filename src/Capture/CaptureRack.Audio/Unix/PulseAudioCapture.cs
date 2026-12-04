using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CaptureRack.Core;
using static CaptureRack.Audio.PulseAudio;

namespace CaptureRack.Audio;

[SupportedOSPlatform("linux")]
public static partial class PulseAudioCapture
{
    public static IReadOnlyList<PcmInputDevice> ListDevices(CancellationToken token)
    {
        using var client = new Client(token);
        var devices = new List<PcmInputDevice>();
        bool complete = false;
        SinkCallback read = (_, info, end, _) =>
        {
            if (end != 0) { complete = end > 0; return; }
            if (info == 0) return;
            var entry = Marshal.PtrToStructure<SourceInfo>(info);
            string? id = Marshal.PtrToStringUTF8(entry.Name);
            if (string.IsNullOrEmpty(id) || entry.Spec.Channels == 0 || entry.Spec.Rate is 0 or > int.MaxValue) return;
            // Ask for packed PCM at the endpoint rate and channel count. Floats are converted to S32 by the server.
            int bits = entry.Spec.Format switch { 0 or 1 or 2 or 3 or 4 => 16, 9 or 10 or 11 or 12 => 24, _ => 32 };
            devices.Add(new(id, Marshal.PtrToStringUTF8(entry.Description) ?? id,
                (int)entry.Spec.Rate, entry.Spec.Channels, bits));
        };
        client.Query(pa_context_get_source_info_list(client.Context, Marshal.GetFunctionPointerForDelegate(read), 0), read);
        if (!complete) throw client.Error();
        return devices;
    }

    // The caller supplies a monotonic origin shared with video. Bytes are borrowed until receive returns.
    public static unsafe void Run(PcmInputDevice device, long hostOrigin, Action<CaptureSample> receive, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(device.Id);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(device.Rate);
        if (device.Channels is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(device));
        int format = device.Bits switch { 16 => 3, 24 => 9, 32 => 7, _ => throw new NotSupportedException("Unsupported PulseAudio PCM depth.") };
        int align = device.Channels * (device.Bits / 8);
        var spec = new SampleSpec { Format = format, Rate = (uint)device.Rate, Channels = (byte)device.Channels };
        var buffer = new BufferAttributes
        {
            Maximum = uint.MaxValue,
            Target = uint.MaxValue,
            Prebuffer = uint.MaxValue,
            MinimumRequest = uint.MaxValue,
            Fragment = checked((uint)(Math.Max(1, device.Rate / 100) * align))
        };
        using var client = new Client(token);
        var stream = pa_stream_new(client.Context, "Camera audio", in spec, 0);
        if (stream == 0) throw client.Error();
        try
        {
            const int dontMove = 0x200, noRemapChannels = 0x10, autoTimingUpdate = 8, interpolateTiming = 2, adjustLatency = 0x2000;
            if (pa_stream_connect_record(stream, device.Id, in buffer, dontMove | noRemapChannels | autoTimingUpdate | interpolateTiming | adjustLatency) < 0)
                throw client.Error();
            client.Wait(() => pa_stream_get_state(stream) switch
            {
                ReadyStream => true,
                > ReadyStream => throw client.Error(),
                _ => false
            });
            if (Marshal.PtrToStringUTF8(pa_stream_get_device_name(stream)) != device.Id)
                throw new IOException("PulseAudio attached the recording stream to a different input.");
            TimeSpan? origin = null;
            long frames = 0;
            while (!token.IsCancellationRequested)
            {
                client.Iterate();
                if (pa_stream_get_state(stream) != ReadyStream || pa_stream_peek(stream, out var data, out var bytes) < 0)
                    throw client.Error();
                if (bytes == 0) { token.WaitHandle.WaitOne(2); continue; }
                if (data == 0 || bytes % (nuint)align != 0)
                {
                    throw new IOException($"PulseAudio delivered a gap or incomplete PCM block ({bytes} bytes).");
                }
                long count = checked((int)bytes) / align;
                if (origin == null)
                {
                    long latency = pa_stream_get_latency(stream, out ulong usec, out int negative) == 0
                        ? checked((long)usec * (negative == 0 ? 10 : -10))
                        : TimeSpan.FromSeconds((double)count / device.Rate).Ticks;
                    origin = Stopwatch.GetElapsedTime(hostOrigin) - TimeSpan.FromTicks(latency);
                }
                var start = origin.Value + TimeSpan.FromSeconds((double)frames / device.Rate);
                frames += count;
                var end = origin.Value + TimeSpan.FromSeconds((double)frames / device.Rate);
                receive(new CaptureSample(new ReadOnlySpan<byte>((void*)data, (int)bytes), false, start, end));
                if (pa_stream_drop(stream) < 0) throw client.Error();
            }
        }
        finally
        {
            if (pa_stream_get_state(stream) == ReadyStream) _ = pa_stream_disconnect(stream);
            pa_stream_unref(stream);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SourceInfo { internal nint Name; internal uint Index; internal nint Description; internal SampleSpec Spec; }

    [LibraryImport(Library)] private static partial nint pa_context_get_source_info_list(nint context, nint callback, nint user);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] private static partial int pa_stream_connect_record(nint stream, string device, in BufferAttributes buffer, int flags);
    [LibraryImport(Library)] private static partial int pa_stream_peek(nint stream, out nint data, out nuint bytes);
    [LibraryImport(Library)] private static partial int pa_stream_drop(nint stream);
    [LibraryImport(Library)] private static partial int pa_stream_get_latency(nint stream, out ulong usec, out int negative);
}
