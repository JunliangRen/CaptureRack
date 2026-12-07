using CaptureRack.Audio;
using CaptureRack.Camera.Linux;
using CaptureRack.Camera.MacOS;
using CaptureRack.Core;

namespace CaptureRack.Camera;

public enum CameraScan { Unknown, Progressive, TopFirst, BottomFirst }

public sealed record CameraVideoFormat(CameraSize Size, string Encoding, FrameInterval? Interval, int Stride, CameraScan Scan)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool UnknownLayout { get; init; }

    internal static bool CanRecordMpeg2(CameraSize? size, FrameInterval? interval) =>
        size is { Width: > 0 and <= 8192, Height: > 0 and <= 8192 } && interval is { Numerator: > 0, Denominator: > 0 };

    public bool CanRecord => !UnknownLayout && (Encoding == "MPEG2" ? CanRecordMpeg2(Size, Interval) : Interval.HasValue && (Encoding == "MJPG" ||
        CameraPacked422.RowBytes(Encoding, Size.Width) is { } row && Stride == row ||
        CameraYuv420.FromEncoding(Encoding).HasValue && Stride == Size.Width ||
        PackedRgbLayout.FromEncoding(Encoding) is { } rgb && Stride == (long)Size.Width * rgb.BytesPerPixel));

    public bool IsComplete(int count) => !UnknownLayout && count > 0 && (Encoding is "MJPG" or "H264" or "HEVC" or "MPEG2" || count == (long)Stride * (Size.Height + (CameraYuv420.FromEncoding(Encoding).HasValue ? Size.Height / 2 : 0)));
}

// The payload is owned by the capture backend until receive returns.
public delegate void CameraVideoHandler(CaptureSample sample, CameraScan scan, bool corrupt);

public static class CameraVideoStream
{
    // These compressed samples have a driver-reported payload length and no row stride.
    internal static string? PacketEncoding(uint? subtype, bool apple, bool inspectPackets = false) => (apple, subtype) switch
    {
        (false, 0x34363248) or (true, 0x61766331) when inspectPackets => "H264", // V4L2 H264 / Core Media avc1
        (false, 0x43564548) or (true, 0x68766331) when inspectPackets => "HEVC", // HEVC / hvc1
        (false, 0x3247504d) or (true, 0x6d703276) => "MPEG2", // MPG2 / mp2v
        _ => null
    };

    // Inter-frame streams can arrive in decoding order with nonmonotonic presentation timestamps.
    internal static bool AllowsReorderedPictures(uint subtype, bool apple) =>
        PacketEncoding(subtype, apple, inspectPackets: true) is "MPEG2" or "H264" or "HEVC";

    public static bool SupportsRecordOnly(CameraInspectorMode? mode, bool apple) =>
        mode != null && PacketEncoding(mode.PixelCode, apple) == "MPEG2" && CameraVideoFormat.CanRecordMpeg2(mode.Size, mode.Interval);

    public static string? LinuxEncoding(uint? code) => code switch
    {
        0x59455247 => "gray", // GREY
        0x20363159 => "gray16le", // Y16
        0xa0363159 => "gray16be", // Y16 with the V4L2 big-endian flag
        0x33424752 => "rgb24", // RGB3
        0x33524742 => "bgr24", // BGR3
        0x34325241 => "bgra", // AR24
        0x34325258 => "bgr0", // XR24
        0x34324152 => "abgr", // RA24
        0x34325852 => "0bgr", // RX24
        0x34324241 => "rgba", // AB24
        0x34324258 => "rgb0", // XB24
        0x34324142 => "argb", // BA24
        0x34325842 => "0rgb", // BX24
        V4l2Yuv420.Nv12 or V4l2Yuv420.Nv12M => "NV12",
        V4l2Yuv420.Yu12 or V4l2Yuv420.Ym12 => "I420",
        V4l2Yuv420.Yv12 or V4l2Yuv420.Ym21 => "YV12",
        0x56595559 => "YUY2",
        0x55595659 => "YVYU",
        0x59565955 => "UYVY",
        0x47504a4d => "MJPG",
        _ => null
    };

    public static string? AppleEncoding(uint? code) => code switch
    {
        0x4c303038 => "gray", // L008
        0x4c303136 => "gray16le", // L016
        0x62313667 => "gray16be", // b16g
        0x79343230 => "I420", // y420
        0x66343230 => "f420", // f420
        24 => "rgb24",
        32 => "argb",
        0x32344247 => "bgr24", // 24BG
        0x42475241 => "bgra", // BGRA
        0x52474241 => "rgba", // RGBA
        0x41424752 => "abgr", // ABGR
        0x34323076 => "NV12", // 420v (video range)
        0x34323066 => "420f", // full-range bi-planar YCbCr
        0x76323130 => "v210",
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
        CameraVideoHandler receive, Action dropped, CancellationToken cancellation, long? hostOrigin, Action<CameraPropertyAccess>? controlsReady) =>
        Run(device, mode, negotiated, (s, scan, corrupt, _) => receive(s, scan, corrupt), dropped, hostOrigin, controlsReady, inspectPackets: false, cancellation);

    internal static void Run(string device, CameraInspectorMode mode, Action<CameraVideoFormat> negotiated,
        CameraInspectionSample receive, Action dropped, long? hostOrigin, Action<CameraPropertyAccess>? controlsReady,
        bool inspectPackets, CancellationToken cancellation)
    {
        if (OperatingSystem.IsMacOS())
        {
            AvCameraStream.RunPackets(device, mode, negotiated, receive, dropped, cancellation, inspectPackets: inspectPackets);
            return;
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        V4l2Yuv420? yuv = null;
        V4l2PackedRows? packed = null;
        V4l2Stream.Run(device, mode.ToV4l2Mode(), format =>
        {
            if (inspectPackets && LinuxEncoding(mode.PixelCode) == null && PacketEncoding(mode.PixelCode, false, true) == null)
            {
                if (mode.PixelCode == 0 || format.FourCc != mode.PixelCode)
                    throw new InvalidDataException("The camera did not negotiate the selected sample format.");
                negotiated(new(format.Size, mode.Encoding, format.Interval, 0, LinuxScan(format.Field)) { UnknownLayout = true });
                return;
            }
            if (PacketEncoding(mode.PixelCode, false, inspectPackets) is { } encoding)
            {
                if (format.FourCc != mode.PixelCode || format.Planes.Count != 1)
                    throw new InvalidDataException("The camera did not negotiate the selected compressed stream.");
                negotiated(new(format.Size, encoding, format.Interval, 0, LinuxScan(format.Field)));
                return;
            }
            if (LinuxEncoding(format.FourCc) is not { } tag ||
                format.Size.Width > 8192 || format.Size.Height > 8192 || format.Field is 2 or 3 or 5 or 6 or 7)
                throw new NotSupportedException("Unsupported negotiated V4L2 picture layout.");
            if (CameraYuv420.FromEncoding(tag).HasValue) yuv = new(format);
            else if (format.Planes.Count != 1) throw new NotSupportedException("Expected a single packed V4L2 plane.");
            else if (tag != "MJPG") packed = new(format.Size, format.Planes[0].BytesPerLine, tag);
            int stride = packed?.RowBytes ?? checked((int)(yuv == null ? format.Planes[0].BytesPerLine : format.Size.Width));
            negotiated(new(format.Size, yuv?.Encoding ?? tag, format.Interval, stride, LinuxScan(format.Field)));
        }, (sample, lengths, _, flags, field) =>
        {
            bool corrupt = (flags & 0x40) != 0;
            var scan = LinuxScan(field);
            if (yuv == null && packed == null) receive(sample, scan, corrupt);
            else
            {
                var pixels = yuv != null ? yuv.Pack(sample.Bytes, lengths) : packed!.Pack(sample.Bytes);
                receive(new(pixels, sample.Discontinuity, sample.StartTime, sample.EndTime) { FrameSequence = sample.FrameSequence },
                    scan, corrupt || pixels.IsEmpty);
            }
        }, cancellation, hostOrigin, controlsReady);
    }
}
