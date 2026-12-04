using System.ComponentModel;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using static CaptureRack.Camera.Linux.V4l2Io;

namespace CaptureRack.Camera.Linux;

public sealed record CameraNode(string Path, string Name);
public sealed record CameraNodeError(string Path, string Message);
public sealed record CameraDiscovery(CameraNode[] Devices, CameraNodeError[] Errors);
public sealed record CameraPixelFormat(uint BufferType, uint FourCc, string Encoding, CameraSizeRange[] Sizes);
public sealed record CameraMode(CameraPixelFormat Format, CameraSize? Size, FrameInterval? Interval)
{
    public FrameIntervalRange? IntervalRange { get; init; }
}
public sealed record CameraProbe(CameraActiveFormat[] Active, CameraMode[] Choices);
public sealed record CameraActiveFormat(uint BufferType, uint FourCc, CameraSize Size, FrameInterval? Interval);

public sealed class V4l2Camera : IDisposable
{
    private readonly SafeFileHandle fd;
    private readonly uint caps;
    private string Name { get; }

    private V4l2Camera(SafeFileHandle fd, uint caps, string name) => (this.fd, this.caps, Name) = (fd, caps, name);
    public void Dispose() => fd.Dispose();

    [SupportedOSPlatform("linux")]
    public static CameraDiscovery Discover(CancellationToken cancellation = default) => Discover("/dev", cancellation);

    [SupportedOSPlatform("linux")]
    public static CameraDiscovery Discover(string deviceDirectory, CancellationToken cancellation)
    {
        List<CameraNode> devices = [];
        List<CameraNodeError> errors = [];
        foreach (var path in Directory.EnumerateFiles(deviceDirectory, "video*").Order(StringComparer.Ordinal))
        {
            if (!uint.TryParse(Path.GetFileName(path).AsSpan(5), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out _)) continue;
            cancellation.ThrowIfCancellationRequested();
            try
            {
                using var camera = OpenCaptureNode(path);
                if (camera != null) devices.Add(new(path, camera.Name));
            }
            catch (Win32Exception error) { errors.Add(new(path, error.Message)); }
        }
        return new([.. devices], [.. errors]);
    }

    [SupportedOSPlatform("linux")]
    public static V4l2Camera? OpenCaptureNode(string path)
    {
        if (IntPtr.Size != 8 || !BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("V4L2 capture requires a little-endian 64-bit Linux host.");
        var handle = OpenNode(path);
        try
        {
            Capability info = default;
            if (Read(handle, 0, ref info, query: true))
            {
                var capabilities = CaptureCapabilities(info.Capabilities, info.DeviceCaps);
                if (capabilities != 0) return new(handle, capabilities, V4l2Io.Name(info.Card));
            }
        }
        catch { handle.Dispose(); throw; }
        handle.Dispose();
        return null;
    }

    internal static uint CaptureCapabilities(uint all, uint device)
    {
        uint flags = (all & 0x80000000) != 0 ? device : all;
        return (flags & (0x4000 | 0x8000)) == 0 ? flags & (1u | 0x1000u) : 0;
    }

    private IEnumerable<uint> BufferTypes()
    {
        if ((caps & 1) != 0) yield return 1; // VIDEO_CAPTURE
        if ((caps & 0x1000) != 0) yield return 9; // VIDEO_CAPTURE_MPLANE
    }

    private CameraActiveFormat[] ReadCurrent()
    {
        List<CameraActiveFormat> current = [];
        foreach (var type in BufferTypes())
        {
            ActiveFormat fmt = new() { Type = type };
            if (!Read(fd, 4, ref fmt) || fmt.Width == 0 || fmt.Height == 0) continue;
            StreamParameters parm = new() { Type = type };
            FrameInterval? interval = Read(fd, 21, ref parm) && (parm.Capabilities & 0x1000) != 0 &&
                parm.Numerator != 0 && parm.Denominator != 0 ? new(parm.Numerator, parm.Denominator) : null;
            current.Add(new(type, fmt.PixelFormat, new(fmt.Width, fmt.Height), interval));
        }
        return [.. current];
    }

    public CameraProbe Probe(CancellationToken cancellation = default)
    {
        var active = ReadCurrent();
        var choices = ExpandModes(ReadFormats(cancellation), active, (code, size) => ReadIntervals(code, size, cancellation));
        return new(active, choices);
    }

    internal static CameraMode[] ExpandModes(CameraPixelFormat[] formats, CameraActiveFormat[] active,
        Func<uint, CameraSize, FrameIntervalRange[]> readIntervals)
    {
        List<CameraMode> choices = [];
        foreach (var format in formats)
        {
            var current = active.FirstOrDefault(a => a.BufferType == format.BufferType && a.FourCc == format.FourCc);
            var sizes = format.Sizes.SelectMany(r => CameraModePresets.Sizes(r, current?.Size)).Distinct().ToList();
            if (sizes.Count == 0 && current != null) sizes.Add(current.Size);
            if (sizes.Count == 0) choices.Add(new(format, null, null));
            foreach (var size in sizes)
            {
                var actual = size == current?.Size ? current.Interval : null;
                var ranges = readIntervals(format.FourCc, size);
                var rates = ranges.SelectMany(r => CameraModePresets.Intervals(r, actual)).Distinct().ToList();
                if (rates.Count == 0) choices.Add(new(format, size, actual));
                else choices.AddRange(rates.Select(rate => new CameraMode(format, size, rate)
                {
                    IntervalRange = ranges.FirstOrDefault(r => r.Minimum != r.Maximum && r.Contains(rate))
                }));
            }
        }
        return [.. choices];
    }

    public CameraPixelFormat[] ReadFormats(CancellationToken cancellation = default)
    {
        List<CameraPixelFormat> formats = [];
        foreach (var type in BufferTypes())
        {
            for (uint i = 0; ; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                Format fmt = new() { Type = type, Index = i };
                if (!Read(fd, 2, ref fmt)) break;
                List<CameraSizeRange> sizes = [];
                for (uint j = 0; ; j++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Size size = new() { Index = j, PixelFormat = fmt.PixelFormat };
                    if (!Read(fd, 74, ref size)) break;
                    if (DecodeSize(size) is { } range) sizes.Add(range);
                    if (size.Type != 1) break;
                }
                formats.Add(new(type, fmt.PixelFormat, FourCcName(fmt.PixelFormat), [.. sizes]));
            }
        }
        return [.. formats];
    }

    public FrameIntervalRange[] ReadIntervals(uint fourCc, CameraSize size, CancellationToken cancellation = default)
    {
        List<FrameIntervalRange> rates = [];
        for (uint i = 0; ; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            Interval entry = new() { Index = i, PixelFormat = fourCc, Width = size.Width, Height = size.Height };
            if (!Read(fd, 75, ref entry)) break;
            if (DecodeInterval(entry) is { } range) rates.Add(range);
            if (entry.Type != 1) break;
        }
        return [.. rates];
    }

    internal static CameraSizeRange? DecodeSize(Size entry)
    {
        var values = entry.Values;
        CameraSize minimum = entry.Type == 1 ? new(values[0], values[1]) : new(values[0], values[3]);
        var maximum = entry.Type == 1 ? minimum : new(values[1], values[4]);
        CameraSize step = entry.Type == 3 ? new(values[2], values[5]) : new(1, 1);
        var range = new CameraSizeRange(minimum, maximum, step);
        return entry.Type is >= 1 and <= 3 && range.Contains(minimum) ? range : null;
    }

    internal static FrameIntervalRange? DecodeInterval(Interval entry)
    {
        var v = entry.Values;
        if (entry.Type is < 1 or > 3 || v[0] == 0 || v[1] == 0) return null;
        FrameInterval min = new(v[0], v[1]);
        if (entry.Type == 1) return new(min, min);
        if (v[2] == 0 || v[3] == 0) return null;
        FrameInterval max = new(v[2], v[3]);
        if (max.CompareTo(min) < 0) return null;
        if (entry.Type == 2) return new(min, max); // V4L2_FRMIVAL_TYPE_CONTINUOUS
        return v[4] != 0 && v[5] != 0 ? new(min, max, new(v[4], v[5])) : null;
    }

    internal static string FourCcName(uint value)
    {
        Span<char> chars = stackalloc char[4];
        for (var i = 0; i < chars.Length; i++) chars[i] = (char)((value >> (8 * i)) & 0x7f);
        return new string(chars) + ((value & 0x80000000) != 0 ? "-BE" : "");
    }
}
