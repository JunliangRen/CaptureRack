using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CaptureRack.Core;

namespace CaptureRack.Camera.MacOS;

internal static unsafe partial class AvCameraStream
{
    [LibraryImport("CaptureRackAvCamera", EntryPoint = "cr_camera_run", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Capture(string id, uint index, uint subtype, uint width, uint height,
        uint numerator, uint denominator, nint context, delegate* unmanaged<nint, int> stop,
        delegate* unmanaged<nint, byte*, nuint, int, long, long, int, void> frame);

    [LibraryImport("CaptureRackAvCamera", EntryPoint = "cr_camera_free")]
    private static partial void Free(nint error);

    [SupportedOSPlatform("macos")]
    internal static void Run(string id, CameraInspectorMode mode, Action<CameraVideoFormat> negotiated,
        CameraVideoHandler receive, Action dropped, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var state = new Receiver(mode, negotiated, receive, dropped);
        var handle = GCHandle.Alloc((state, token));
        try
        {
            var size = state.Format.Size;
            var error = Capture(id, mode.FormatId, mode.PixelCode, size.Width, size.Height,
                mode.Interval?.Numerator ?? 0, mode.Interval?.Denominator ?? 0, GCHandle.ToIntPtr(handle), &Stop, &Frame);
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
    private static void Frame(nint context, byte* bytes, nuint length, int scan, long pts, long duration, int isDrop)
    {
        var (state, token) = Context(context);
        if (state.Failure != null || token.IsCancellationRequested) return;
        try
        {
            if (isDrop != 0) state.Drop();
            else state.Deliver(new ReadOnlySpan<byte>(bytes, checked((int)length)), (CameraScan)scan, pts, duration);
        }
        catch (Exception ex) { state.Failure = ExceptionDispatchInfo.Capture(ex); }
    }

    internal sealed class Receiver(CameraInspectorMode mode, Action<CameraVideoFormat> negotiated, CameraVideoHandler receive, Action dropped)
    {
        internal CameraVideoFormat Format { get; private set; } = Describe(mode);
        internal volatile ExceptionDispatchInfo? Failure;
        private bool started, gap;
        private long? origin, previous;

        private static CameraVideoFormat Describe(CameraInspectorMode mode)
        {
            if (mode.Size is not { Width: > 0 and <= 8192, Height: > 0 and <= 8192 } size ||
                CameraVideoStream.AppleEncoding(mode.PixelCode) is not { } encoding)
                throw new NotSupportedException("Unsupported AVFoundation picture layout.");
            if (encoding is "NV12" or "420f" && ((size.Width | size.Height) & 1) != 0)
                throw new NotSupportedException("A bi-planar camera frame requires even dimensions.");
            var stride = encoding switch { "MJPG" => 0u, "NV12" or "420f" => size.Width, _ => (size.Width + 1) / 2 * 4 };
            return new(size, encoding, mode.Interval, (int)stride, CameraScan.Unknown);
        }

        internal void Drop()
        {
            gap = true;
            dropped();
        }

        internal void Deliver(ReadOnlySpan<byte> bytes, CameraScan scan, long pts, long duration)
        {
            if (!Format.IsComplete(bytes.Length)) throw new InvalidDataException("Incomplete AVFoundation frame.");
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
                origin ??= pts;
                start = TimeSpan.FromTicks(checked(pts - origin.Value));
                if (duration > 0) end = start + TimeSpan.FromTicks(duration);
                gap |= pts < previous;
                previous = pts;
            }
            receive(new CaptureSample(bytes, gap, start, end), scan, false);
            gap = false;
        }
    }
}
