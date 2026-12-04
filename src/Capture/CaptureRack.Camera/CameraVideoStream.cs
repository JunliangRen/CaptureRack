using CaptureRack.Audio;
using CaptureRack.Camera.Linux;
using CaptureRack.Camera.MacOS;
using CaptureRack.Core;

namespace CaptureRack.Camera;

public enum CameraScan { Unknown, Progressive, TopFirst, BottomFirst }

public sealed record CameraVideoFormat(CameraSize Size, string Encoding, FrameInterval? Interval, int Stride, CameraScan Scan)
{
    public bool CanRecord => Interval.HasValue && (Encoding == "MJPG" ||
        Encoding is "YUY2" or "UYVY" && Stride == ((long)Size.Width + 1) / 2 * 4 ||
        Encoding is "NV12" or "420f" && Stride == Size.Width);

    public bool IsComplete(int count) => count > 0 && (Encoding == "MJPG" || count == (long)Stride * (Size.Height + (Encoding is "NV12" or "420f" ? Size.Height / 2 : 0)));
}

// The payload is owned by the capture backend until receive returns.
public delegate void CameraVideoHandler(CaptureSample sample, CameraScan scan, bool corrupt);

public static class CameraVideoStream
{
    public static string? LinuxEncoding(uint? code) => code switch
    {
        0x56595559 => "YUY2",
        0x59565955 => "UYVY",
        0x47504a4d => "MJPG",
        _ => null
    };

    public static string? AppleEncoding(uint? code) => code switch
    {
        0x34323076 => "NV12", // 420v (video range)
        0x34323066 => "420f", // full-range bi-planar YCbCr
        0x79757673 => "YUY2", // yuvs
        0x32767579 => "UYVY", // 2vuy
        0x6a706567 or 0x646d6231 => "MJPG", // jpeg and dmb1 (OpenDML Motion JPEG)
        _ => null
    };

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public static void RunWithAudio(string device, CameraInspectorMode mode, Action<CameraVideoFormat> negotiated,
        CameraVideoHandler receive, Action dropped, CancellationToken cancellation, PcmInputDevice audio,
        Action<CaptureSample> pcm, Action<Exception> audioFailed) =>
        AvCameraStream.Run(device, mode, negotiated, receive, dropped, cancellation, audio, pcm, audioFailed);

    private static CameraScan LinuxScan(uint field) => field switch
    {
        1 => CameraScan.Progressive,
        8 => CameraScan.TopFirst,
        9 => CameraScan.BottomFirst,
        _ => CameraScan.Unknown
    };

    public static void Run(string device, CameraInspectorMode mode, Action<CameraVideoFormat> negotiated,
        CameraVideoHandler receive, Action dropped, CancellationToken cancellation) =>
        Run(device, mode, negotiated, receive, dropped, cancellation, null);

    public static void Run(string device, CameraInspectorMode mode, Action<CameraVideoFormat> negotiated,
        CameraVideoHandler receive, Action dropped, CancellationToken cancellation, long? hostOrigin) =>
        Run(device, mode, negotiated, receive, dropped, cancellation, hostOrigin, null);

    public static void Run(string device, CameraInspectorMode mode, Action<CameraVideoFormat> negotiated,
        CameraVideoHandler receive, Action dropped, CancellationToken cancellation, long? hostOrigin, Action<CameraPropertyAccess>? controlsReady)
    {
        if (OperatingSystem.IsMacOS())
        {
            AvCameraStream.Run(device, mode, negotiated, receive, dropped, cancellation);
            return;
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        V4l2Stream.Run(device, mode.ToV4l2Mode(), format =>
        {
            if (LinuxEncoding(format.FourCc) is not { } tag || format.Planes.Count != 1 ||
                format.Size.Width > 8192 || format.Size.Height > 8192 || format.Field is 2 or 3 or 5 or 6 or 7)
                throw new NotSupportedException("Unsupported negotiated V4L2 picture layout.");
            negotiated(new(format.Size, tag, format.Interval, checked((int)format.Planes[0].BytesPerLine), LinuxScan(format.Field)));
        }, (sample, _, _, flags, field) => receive(sample, LinuxScan(field), (flags & 0x40) != 0), cancellation, hostOrigin, controlsReady);
    }
}
