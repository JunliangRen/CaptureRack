using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

using unsafe InitStream = delegate* unmanaged[Cdecl]<nint,
    delegate* unmanaged[Cdecl]<nint, byte*, nuint, uint, uint, nint, int>,
    delegate* unmanaged[Cdecl]<nint, ulong, nint, int>,
    delegate* unmanaged[Cdecl]<nint, ulong*, nint, int>, nint, nint, int>;

namespace CaptureRack.SignalCapture;

// A seekable output lets libFLAC finish STREAMINFO (sample count and MD5) in place.
// CaptureRack buffers the small compressed frames before they reach the filesystem.
internal sealed unsafe class RfFlacWriter : IDisposable
{
    private readonly Api api;
    private readonly Stream output;
    private readonly int[] pcm = new int[32768];
    private GCHandle context;
    private nint encoder, comments;
    private Exception? writeError;

    internal static bool Available => Api.Instance != null;

    internal RfFlacWriter(Stream output, int headerRate, IEnumerable<string> tags)
    {
        api = Api.Instance ?? throw new DllNotFoundException("libFLAC");
        this.output = output;
        try
        {
            encoder = api.NewEncoder();
            comments = api.NewMetadata(4); // FLAC__METADATA_TYPE_VORBIS_COMMENT
            if (encoder == 0 || comments == 0) throw new OutOfMemoryException();
            foreach (var tag in tags)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(tag);
                fixed (byte* text = utf8)
                {
                    var entry = new Comment { Length = (uint)utf8.Length, Text = text };
                    if (api.AddComment(comments, entry, 1) == 0) throw new IOException("Cannot add RF metadata to FLAC.");
                }
            }
            nint block = comments;
            if (api.Compression(encoder, 0) == 0 || api.Channels(encoder, 1) == 0 || api.Bits(encoder, 16) == 0 ||
                api.Rate(encoder, checked((uint)headerRate)) == 0 || api.BlockSize(encoder, 4096) == 0 ||
                api.Metadata(encoder, &block, 1) == 0)
                throw new IOException("Cannot configure the RF FLAC encoder.");
            context = GCHandle.Alloc(this);
            int status = api.Init(encoder, &WriteFrame, &Seek, &Tell, 0, GCHandle.ToIntPtr(context));
            if (status != 0) throw Failure($"initialize ({status})");
        }
        catch { Dispose(); throw; }
    }

    internal void Write(ReadOnlySpan<byte> bytes)
    {
        var samples = MemoryMarshal.Cast<byte, short>(bytes);
        fixed (int* buffer = pcm)
        {
            while (!samples.IsEmpty)
            {
                int count = Math.Min(samples.Length, pcm.Length);
                for (int i = 0; i < count; i++) pcm[i] = samples[i];
                if (api.Process(encoder, buffer, (uint)count) == 0) throw Failure("write");
                samples = samples[count..];
            }
        }
    }

    internal void Finish()
    {
        if (api.Finish(encoder) == 0 || writeError != null) throw Failure("finish");
    }

    private IOException Failure(string stage) => new($"RF FLAC {stage} failed.", writeError);
    private static RfFlacWriter Owner(nint data) => (RfFlacWriter)GCHandle.FromIntPtr(data).Target!;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WriteFrame(nint encoder, byte* bytes, nuint length, uint samples, uint frame, nint data)
    {
        var owner = Owner(data);
        try { owner.output.Write(new ReadOnlySpan<byte>(bytes, checked((int)length))); return 0; }
        catch (Exception ex) { owner.writeError ??= ex; return 1; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Seek(nint encoder, ulong offset, nint data)
    {
        var owner = Owner(data);
        try { owner.output.Position = checked((long)offset); return 0; }
        catch (Exception ex) { owner.writeError ??= ex; return 1; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Tell(nint encoder, ulong* offset, nint data)
    {
        var owner = Owner(data);
        try { *offset = checked((ulong)owner.output.Position); return 0; }
        catch (Exception ex) { owner.writeError ??= ex; return 1; }
    }

    public void Dispose()
    {
        if (encoder != 0) { api.DeleteEncoder(encoder); encoder = 0; }
        if (comments != 0) { api.DeleteMetadata(comments); comments = 0; }
        if (context.IsAllocated) context.Free();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Comment { public uint Length; public byte* Text; }

    private sealed class Api(nint library)
    {
        internal static readonly Api? Instance = Load();

        private static Api? Load()
        {
            string[] names = OperatingSystem.IsWindows()
                ? ["libFLAC.dll", "FLAC.dll", "libFLAC-12.dll", "libFLAC-14.dll"]
                : OperatingSystem.IsMacOS()
                    ? ["libFLAC.dylib", "/opt/homebrew/lib/libFLAC.dylib", "/usr/local/lib/libFLAC.dylib"]
                    : ["libFLAC.so.14", "libFLAC.so.12", "libFLAC.so.8"];
            foreach (var name in names)
            {
                if (!NativeLibrary.TryLoad(name, typeof(RfFlacWriter).Assembly,
                    DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories, out var lib)) continue;
                try { return new Api(lib); }
                catch (EntryPointNotFoundException) { NativeLibrary.Free(lib); }
            }
            return null;
        }

        internal readonly delegate* unmanaged[Cdecl]<nint> NewEncoder = (delegate* unmanaged[Cdecl]<nint>)NativeLibrary.GetExport(library, "FLAC__stream_encoder_new");
        internal readonly delegate* unmanaged[Cdecl]<nint, void> DeleteEncoder = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(library, "FLAC__stream_encoder_delete");
        internal readonly delegate* unmanaged[Cdecl]<nint, uint, int> Channels = Setting(library, "channels"), Bits = Setting(library, "bits_per_sample"),
            Rate = Setting(library, "sample_rate"), BlockSize = Setting(library, "blocksize"), Compression = Setting(library, "compression_level");
        private static delegate* unmanaged[Cdecl]<nint, uint, int> Setting(nint library, string key) =>
            (delegate* unmanaged[Cdecl]<nint, uint, int>)NativeLibrary.GetExport(library, "FLAC__stream_encoder_set_" + key);
        internal readonly delegate* unmanaged[Cdecl]<int, nint> NewMetadata = (delegate* unmanaged[Cdecl]<int, nint>)NativeLibrary.GetExport(library, "FLAC__metadata_object_new");
        internal readonly delegate* unmanaged[Cdecl]<nint, void> DeleteMetadata = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(library, "FLAC__metadata_object_delete");
        internal readonly delegate* unmanaged[Cdecl]<nint, Comment, int, int> AddComment = (delegate* unmanaged[Cdecl]<nint, Comment, int, int>)NativeLibrary.GetExport(library, "FLAC__metadata_object_vorbiscomment_append_comment");
        internal readonly delegate* unmanaged[Cdecl]<nint, nint*, uint, int> Metadata = (delegate* unmanaged[Cdecl]<nint, nint*, uint, int>)NativeLibrary.GetExport(library, "FLAC__stream_encoder_set_metadata");
        internal readonly InitStream Init = (InitStream)NativeLibrary.GetExport(library, "FLAC__stream_encoder_init_stream");
        internal readonly delegate* unmanaged[Cdecl]<nint, int*, uint, int> Process = (delegate* unmanaged[Cdecl]<nint, int*, uint, int>)NativeLibrary.GetExport(library, "FLAC__stream_encoder_process_interleaved");
        internal readonly delegate* unmanaged[Cdecl]<nint, int> Finish = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(library, "FLAC__stream_encoder_finish");
    }
}
