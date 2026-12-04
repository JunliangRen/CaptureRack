using System.Runtime.InteropServices;

namespace CaptureRack.Audio;

internal static partial class PulseAudio
{
    internal const string Library = "libpulse.so.0";
    private const int ReadyContext = 4;
    internal const int ReadyStream = 2;

    // Every context, stream and operation belongs to one non-blocking native mainloop on its calling worker.
    internal sealed class Client : IDisposable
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
    internal struct SampleSpec { internal int Format; internal uint Rate; internal byte Channels; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BufferAttributes { internal uint Maximum, Target, Prebuffer, MinimumRequest, Fragment; }

    // Only the documented prefix of each introspection structure is read.
    [StructLayout(LayoutKind.Sequential)]
    internal struct SinkInfo { internal nint Name; internal uint Index; internal nint Description; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ServerInfo
    {
        internal nint User, Host, Version, Server;
        internal SampleSpec Spec;
        internal nint DefaultSink;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void SinkCallback(nint context, nint info, int end, nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ServerCallback(nint context, nint info, nint user);

    [LibraryImport(Library)] internal static partial nint pa_mainloop_new();
    [LibraryImport(Library)] internal static partial nint pa_mainloop_get_api(nint loop);
    [LibraryImport(Library)] internal static partial int pa_mainloop_iterate(nint loop, int block, out int result);
    [LibraryImport(Library)] internal static partial void pa_mainloop_free(nint loop);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] internal static partial nint pa_context_new(nint api, string name);
    [LibraryImport(Library)] internal static partial int pa_context_connect(nint context, nint server, int flags, nint spawn);
    [LibraryImport(Library)] internal static partial int pa_context_get_state(nint context);
    [LibraryImport(Library)] internal static partial void pa_context_disconnect(nint context);
    [LibraryImport(Library)] internal static partial void pa_context_unref(nint context);
    [LibraryImport(Library)] internal static partial int pa_context_errno(nint context);
    [LibraryImport(Library)] internal static partial nint pa_strerror(int error);
    [LibraryImport(Library)] internal static partial nint pa_context_get_server_info(nint context, nint callback, nint user);
    [LibraryImport(Library)] internal static partial nint pa_context_get_sink_info_list(nint context, nint callback, nint user);
    [LibraryImport(Library)] internal static partial int pa_operation_get_state(nint operation);
    [LibraryImport(Library)] internal static partial void pa_operation_cancel(nint operation);
    [LibraryImport(Library)] internal static partial void pa_operation_unref(nint operation);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] internal static partial nint pa_stream_new(nint context, string name, in SampleSpec spec, nint channels);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] internal static partial int pa_stream_connect_playback(nint stream, string device, in BufferAttributes buffer, int flags, nint volume, nint sync);
    [LibraryImport(Library)] internal static partial int pa_stream_get_state(nint stream);
    [LibraryImport(Library)] internal static partial nint pa_stream_get_device_name(nint stream);
    [LibraryImport(Library)] internal static partial nuint pa_stream_writable_size(nint stream);
    [LibraryImport(Library)] internal static partial int pa_stream_write(nint stream, nint data, nuint bytes, nint free, long offset, int seek);
    [LibraryImport(Library)] internal static partial int pa_stream_disconnect(nint stream);
    [LibraryImport(Library)] internal static partial void pa_stream_unref(nint stream);
}
