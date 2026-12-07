using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CaptureRack.Core;
using CaptureRack.Audio;

namespace CaptureRack.Camera.MacOS;

internal static unsafe partial class AvCameraStream
{
    [LibraryImport("CaptureRackAvCamera", EntryPoint = "cr_camera_run_av_v2", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Capture(string id, uint index, uint subtype, uint width, uint height,
        uint numerator, uint denominator, nint context, delegate* unmanaged<nint, int> stop,
        delegate* unmanaged<nint, byte*, nuint, int, long, long, int, void> frame,
        string? audioDevice, int rate, int channels, int bits, delegate* unmanaged<nint, byte*, nuint, long, long, nint, void> pcm, int metadataOnly);

    [LibraryImport("CaptureRackAvCamera", EntryPoint = "cr_camera_free")]
    private static partial void Free(nint error);

    [SupportedOSPlatform("macos")]
    internal static void Run(string id, CameraInspectorMode mode, Action<CameraVideoFormat> negotiated,
        CameraVideoHandler receive, Action dropped, CancellationToken token,
        PcmInputDevice? audio = null, Action<CaptureSample>? pcm = null, Action<Exception>? audioFailed = null) =>
        RunPackets(id, mode, negotiated, (s, scan, corrupt, _) => receive(s, scan, corrupt), dropped, token, audio, pcm, audioFailed);

    [SupportedOSPlatform("macos")]
    internal static void RunPackets(string id, CameraInspectorMode mode, Action<CameraVideoFormat> negotiated,
        CameraInspectionSample receive, Action dropped, CancellationToken token,
        PcmInputDevice? audio = null, Action<CaptureSample>? pcm = null, Action<Exception>? audioFailed = null, bool inspectPackets = false)
    {
        token.ThrowIfCancellationRequested();
        if (audio != null && (pcm == null || audioFailed == null)) throw new ArgumentException("Missing PCM callbacks.");
        var state = new Receiver(mode, negotiated, receive, dropped, pcm, audioFailed, inspectPackets);
        var handle = GCHandle.Alloc((state, token));
        try
        {
            var size = state.Format.Size;
            var error = Capture(id, mode.FormatId, mode.PixelCode, size.Width, size.Height,
                mode.Interval?.Numerator ?? 0, mode.Interval?.Denominator ?? 0, GCHandle.ToIntPtr(handle), &Stop, &Frame,
                audio?.Id, audio?.Rate ?? 0, audio?.Channels ?? 0, audio?.Bits ?? 0, &Pcm, state.Format.UnknownLayout ? 1 : 0);
            try
            {
                state.Failure?.Throw();
                if (error != 0) throw new IOException(Marshal.PtrToStringUTF8(error));
            }
            finally { if (error != 0) Free(error); }
        }
        finally { handle.Free(); } // Native capture drains its serial delegate queue before returning.
    }

    private static (Receiver State, CancellationToken Token) Context(nint context) =>
        ((Receiver, CancellationToken))GCHandle.FromIntPtr(context).Target!;

    [UnmanagedCallersOnly]
    private static int Stop(nint context)
    {
        var (state, token) = Context(context);
        return token.IsCancellationRequested || state.Failure != null ? 1 : 0;
    }

    [UnmanagedCallersOnly]
    private static void Frame(nint context, byte* bytes, nuint length, int scan, long pts, long duration, int kind)
    {
        var (state, token) = Context(context);
        if (state.Failure != null || token.IsCancellationRequested) return;
        try
        {
            if (kind == 1) state.Drop();
            else if (kind == 2 && bytes == null) state.Deliver([], (CameraScan)scan, pts, duration, checked((int)length));
            else if (kind == 0 && (bytes != null || length == 0)) state.Deliver(new ReadOnlySpan<byte>(bytes, checked((int)length)), (CameraScan)scan, pts, duration);
            else throw new InvalidDataException("Invalid AVFoundation sample callback.");
        }
        catch (Exception ex) { state.Failure = ExceptionDispatchInfo.Capture(ex); }
    }

    [UnmanagedCallersOnly]
    private static void Pcm(nint context, byte* bytes, nuint size, long pts, long duration, nint error)
    {
        var (state, token) = Context(context);
        if (state.Failure != null || token.IsCancellationRequested) return;
        try
        {
            if (error != 0) state.AudioFailure(new IOException(Marshal.PtrToStringUTF8(error)));
            else state.DeliverPcm(new ReadOnlySpan<byte>(bytes, checked((int)size)), pts, duration);
        }
        catch (Exception ex) { state.Failure = ExceptionDispatchInfo.Capture(ex); }
    }

    internal sealed class Receiver(CameraInspectorMode mode, Action<CameraVideoFormat> negotiated, CameraInspectionSample receive,
        Action dropped, Action<CaptureSample>? pcm = null, Action<Exception>? audioFailed = null, bool inspectPackets = false)
    {
        internal CameraVideoFormat Format { get; private set; } = Describe(mode, inspectPackets);
        internal volatile ExceptionDispatchInfo? Failure;
        private readonly bool allowsReordering = CameraVideoStream.AllowsReorderedPictures(mode.PixelCode, apple: true);
        private bool started, gap;
        private long? origin, previous;

        // Both callbacks run on one serial queue and use the same AVCaptureSession timebase.
        private TimeSpan Offset(long pts) => TimeSpan.FromTicks(checked(pts - (origin ??= pts)));

        internal void AudioFailure(Exception error) => audioFailed?.Invoke(error);

        internal void DeliverPcm(ReadOnlySpan<byte> bytes, long pts, long duration)
        {
            var start = Offset(pts);
            pcm?.Invoke(new CaptureSample(bytes, false, start, start + TimeSpan.FromTicks(duration)));
        }

        private static CameraVideoFormat Describe(CameraInspectorMode mode, bool inspectPackets)
        {
            if (mode.Size is not { Width: > 0 and <= 8192, Height: > 0 and <= 8192 } size)
                throw new NotSupportedException("Unsupported AVFoundation picture dimensions.");
            var encoding = CameraVideoStream.AppleEncoding(mode.PixelCode) ?? CameraVideoStream.PacketEncoding(mode.PixelCode, true, inspectPackets);
            if (encoding == null)
            {
                if (inspectPackets && mode.PixelCode != 0)
                    return new(size, mode.Encoding, mode.Interval, 0, CameraScan.Unknown) { UnknownLayout = true };
                throw new NotSupportedException("Unsupported AVFoundation picture layout.");
            }
            bool yuv420 = CameraYuv420.FromEncoding(encoding).HasValue;
            if (yuv420 && ((size.Width | size.Height) & 1) != 0)
                throw new NotSupportedException("Camera 4:2:0 capture requires even dimensions.");
            var stride = encoding switch
            {
                "MJPG" or "H264" or "HEVC" or "MPEG2" => 0u,
                _ when yuv420 => size.Width,
                _ when PackedRgbLayout.FromEncoding(encoding) is { } rgb => size.Width * (uint)rgb.BytesPerPixel,
                _ => checked((uint)(CameraPacked422.RowBytes(encoding, size.Width) ??
                    throw new NotSupportedException("Unsupported packed camera dimensions.")))
            };
            return new(size, encoding, mode.Interval, (int)stride, CameraScan.Unknown);
        }

        internal void Drop()
        {
            gap = true;
            dropped();
        }

        internal void Deliver(ReadOnlySpan<byte> bytes, CameraScan scan, long pts, long duration, int? bufferBytes = null)
        {
            if (Format.UnknownLayout != bufferBytes.HasValue || bufferBytes < 0 || (bufferBytes.HasValue && !bytes.IsEmpty))
                throw new InvalidDataException("Unexpected AVFoundation buffer layout.");
            if (!Format.UnknownLayout && !Format.IsComplete(bytes.Length))
                throw new InvalidDataException("Incomplete AVFoundation frame.");
            if (!started)
            {
                Format = Format with { Scan = scan };
                negotiated(Format);
                started = true;
            }
            else if (Format.Scan != scan) throw new InvalidDataException("Camera field order changed during capture.");
            TimeSpan? start = null, end = null;
            if (pts != long.MinValue)
            {
                start = Offset(pts);
                if (duration > 0) end = start + TimeSpan.FromTicks(duration);
                gap |= !allowsReordering && pts < previous;
                previous = pts;
            }
            receive(new CaptureSample(bytes, gap, start, end), scan, false, bufferBytes);
            gap = false;
        }
    }
}
