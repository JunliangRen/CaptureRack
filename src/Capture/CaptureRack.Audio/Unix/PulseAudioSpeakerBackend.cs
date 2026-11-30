using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CaptureRack.Audio;

internal sealed partial class PulseAudioSpeakerBackend : ISpeakerBackend
{
    private const string Library = "libpulse.so.0";
    private const int ReadyContext = 4;
    private const int ReadyStream = 2;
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

    // Every context, stream and operation belongs to one non-blocking native mainloop on its calling worker.
    private sealed class Client : IDisposable
    {
        private readonly nint loop;
        private readonly CancellationToken cancellation;
        internal nint Context { get; }

        internal Client(CancellationToken cancellation)
        {
            this.cancellation = cancellation;
            loop = pa_mainloop_new();
            if (loop == 0)
                throw new IOException("Could not create the PulseAudio mainloop.");
            try
            {
                Context = pa_context_new(pa_mainloop_get_api(loop), "CaptureRack");
                if (Context == 0)
                    throw new IOException("Could not create the PulseAudio context.");
                const int noAutospawn = 1;
                if (pa_context_connect(Context, 0, noAutospawn, 0) < 0)
                    throw Error();
                Wait(() => pa_context_get_state(Context) == ReadyContext);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal IOException Error() => new("PulseAudio: " + Marshal.PtrToStringUTF8(pa_strerror(pa_context_errno(Context))));

        internal void Iterate()
        {
            cancellation.ThrowIfCancellationRequested();
            if (pa_mainloop_iterate(loop, 0, out _) < 0 || pa_context_get_state(Context) > ReadyContext)
                throw Error();
        }

        internal void Wait(Func<bool> finished)
        {
            var deadline = Environment.TickCount64 + 3000;
            while (!finished())
            {
                Iterate();
                if (Environment.TickCount64 >= deadline)
                    throw new IOException("PulseAudio did not respond within three seconds.");
                cancellation.WaitHandle.WaitOne(2);
            }
        }

        internal void Query(nint operation, Delegate callback)
        {
            if (operation == 0)
                throw Error();
            try
            {
                Wait(() => pa_operation_get_state(operation) != 0);
                if (pa_operation_get_state(operation) != 1)
                    throw Error();
            }
            finally
            {
                if (pa_operation_get_state(operation) == 0)
                    pa_operation_cancel(operation);
                pa_operation_unref(operation);
                GC.KeepAlive(callback);
            }
        }

        internal string ReadDefault()
        {
            string? name = null;
            ServerCallback read = (_, info, _) =>
            {
                if (info != 0)
                    name = Marshal.PtrToStringUTF8(Marshal.PtrToStructure<ServerInfo>(info).DefaultSink);
            };
            Query(pa_context_get_server_info(Context, Marshal.GetFunctionPointerForDelegate(read), 0), read);
            return !string.IsNullOrEmpty(name) ? name : throw new IOException("PulseAudio has no default output.");
        }

        public void Dispose()
        {
            if (Context != 0)
            {
                pa_context_disconnect(Context);
                pa_context_unref(Context);
            }
            pa_mainloop_free(loop);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec { internal int Format; internal uint Rate; internal byte Channels; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttributes { internal uint Maximum, Target, Prebuffer, MinimumRequest, Fragment; }

    // Only the documented prefix of each introspection structure is read.
    [StructLayout(LayoutKind.Sequential)]
    private struct SinkInfo { internal nint Name; internal uint Index; internal nint Description; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServerInfo
    {
        internal nint User, Host, Version, Server;
        internal SampleSpec Spec;
        internal nint DefaultSink;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SinkCallback(nint context, nint info, int end, nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ServerCallback(nint context, nint info, nint user);

    [LibraryImport(Library)] private static partial nint pa_mainloop_new();
    [LibraryImport(Library)] private static partial nint pa_mainloop_get_api(nint loop);
    [LibraryImport(Library)] private static partial int pa_mainloop_iterate(nint loop, int block, out int result);
    [LibraryImport(Library)] private static partial void pa_mainloop_free(nint loop);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] private static partial nint pa_context_new(nint api, string name);
    [LibraryImport(Library)] private static partial int pa_context_connect(nint context, nint server, int flags, nint spawn);
    [LibraryImport(Library)] private static partial int pa_context_get_state(nint context);
    [LibraryImport(Library)] private static partial void pa_context_disconnect(nint context);
    [LibraryImport(Library)] private static partial void pa_context_unref(nint context);
    [LibraryImport(Library)] private static partial int pa_context_errno(nint context);
    [LibraryImport(Library)] private static partial nint pa_strerror(int error);
    [LibraryImport(Library)] private static partial nint pa_context_get_server_info(nint context, nint callback, nint user);
    [LibraryImport(Library)] private static partial nint pa_context_get_sink_info_list(nint context, nint callback, nint user);
    [LibraryImport(Library)] private static partial int pa_operation_get_state(nint operation);
    [LibraryImport(Library)] private static partial void pa_operation_cancel(nint operation);
    [LibraryImport(Library)] private static partial void pa_operation_unref(nint operation);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] private static partial nint pa_stream_new(nint context, string name, in SampleSpec spec, nint channels);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] private static partial int pa_stream_connect_playback(nint stream, string device, in BufferAttributes buffer, int flags, nint volume, nint sync);
    [LibraryImport(Library)] private static partial int pa_stream_get_state(nint stream);
    [LibraryImport(Library)] private static partial nint pa_stream_get_device_name(nint stream);
    [LibraryImport(Library)] private static partial nuint pa_stream_writable_size(nint stream);
    [LibraryImport(Library)] private static partial int pa_stream_write(nint stream, nint data, nuint bytes, nint free, long offset, int seek);
    [LibraryImport(Library)] private static partial int pa_stream_disconnect(nint stream);
    [LibraryImport(Library)] private static partial void pa_stream_unref(nint stream);
}
