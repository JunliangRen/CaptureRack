using System.Diagnostics;
using System.Runtime.InteropServices;
using static CaptureRack.Audio.PulseAudio;

namespace CaptureRack.Audio;

internal sealed class PulseAudioSpeakerBackend : ISpeakerBackend
{
    private const int FrameBytes = 4;

    public IReadOnlyList<PlaybackDevice> ListDevices()
    {
        using var client = new Client(CancellationToken.None);
        var devices = new List<PlaybackDevice>();
        var complete = false;
        SinkCallback read = (_, info, end, _) =>
        {
            if (end > 0)
                complete = true;
            if (info == 0 || end != 0)
                return;
            var sink = Marshal.PtrToStructure<SinkInfo>(info);
            var id = Marshal.PtrToStringUTF8(sink.Name);
            if (!string.IsNullOrEmpty(id))
                devices.Add(new PlaybackDevice(id, Marshal.PtrToStringUTF8(sink.Description) ?? id));
        };
        client.Query(pa_context_get_sink_info_list(client.Context, Marshal.GetFunctionPointerForDelegate(read), 0), read);
        if (!complete)
            throw client.Error();
        return devices;
    }

    public unsafe void Render(SpeakerPlaybackSession session, string deviceId, int sampleRate, CancellationToken cancellation)
    {
        using var client = new Client(cancellation);
        var endpoint = deviceId.Length == 0 ? client.ReadDefault() : deviceId;
        var spec = new SampleSpec { Format = 3, Rate = checked((uint)sampleRate), Channels = 2 }; // PA_SAMPLE_S16LE
        var stream = pa_stream_new(client.Context, "Speaker monitor", in spec, 0);
        if (stream == 0)
            throw client.Error();
        try
        {
            // The receiver delivers up to a video frame of PCM per callback (about 34 ms).
            var bytesPerSecond = checked((uint)(sampleRate * FrameBytes));
            var buffer = new BufferAttributes
            {
                Maximum = uint.MaxValue,
                Target = bytesPerSecond / 8,
                Prebuffer = uint.MaxValue,
                MinimumRequest = bytesPerSecond / 100,
                Fragment = uint.MaxValue
            };
            // Bind the stream to this sink so a disappearing explicit selection cannot silently move elsewhere.
            const int dontMove = 0x200, adjustLatency = 0x2000;
            if (pa_stream_connect_playback(stream, endpoint, in buffer, dontMove | adjustLatency, 0, 0) < 0)
                throw client.Error();
            client.Wait(() =>
            {
                var state = pa_stream_get_state(stream);
                if (state > ReadyStream)
                    throw client.Error();
                return state == ReadyStream;
            });
            if (Marshal.PtrToStringUTF8(pa_stream_get_device_name(stream)) != endpoint)
                throw new IOException("PulseAudio attached the stream to a different output.");
            session.MarkPlaying();
            long writableAt = Environment.TickCount64;
            long nextCheck = Environment.TickCount64 + 500;
            while (!cancellation.IsCancellationRequested)
            {
                client.Iterate();
                if (pa_stream_get_state(stream) != ReadyStream)
                    throw client.Error();
                if (deviceId.Length == 0 && Environment.TickCount64 >= nextCheck)
                {
                    if (endpoint != client.ReadDefault())
                        return;
                    nextCheck = Environment.TickCount64 + 500;
                }
                var available = pa_stream_writable_size(stream);
                if (available == nuint.MaxValue)
                    throw client.Error();
                if (available >= FrameBytes)
                    writableAt = Environment.TickCount64;
                else if (Environment.TickCount64 - writableAt > 3000)
                    throw new IOException("The PulseAudio output stopped consuming audio.");
                var frames = (int)Math.Min((ulong)(available / FrameBytes), (ulong)int.MaxValue);
                while (frames > 0 && session.Take(frames, out var pcm, out _, out _))
                {
                    fixed (byte* data = pcm.AsSpan())
                        if (pa_stream_write(stream, (nint)data, (nuint)pcm.Count, 0, 0, 0) < 0)
                            throw client.Error();
                    frames -= pcm.Count / FrameBytes;
                }
                cancellation.WaitHandle.WaitOne(5);
            }
        }
        finally
        {
            if (pa_stream_get_state(stream) == ReadyStream && pa_stream_disconnect(stream) < 0)
                Trace.TraceWarning("Closing the PulseAudio stream: {0}", client.Error().Message);
            pa_stream_unref(stream);
        }
    }
}
