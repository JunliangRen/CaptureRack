using System.ComponentModel;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using static CaptureRack.Camera.Linux.V4l2Io;

namespace CaptureRack.Camera.Linux;

public sealed record CameraNode(string Path, string Name)
{
    public string PreferredPath { get; init; } = Path;
}
public sealed record CameraNodeError(string Path, string Message);
public sealed record CameraDiscovery(CameraNode[] Devices, CameraNodeError[] Errors);
public sealed record CameraPixelFormat(uint BufferType, uint FourCc, string Encoding, CameraSizeRange[] Sizes);
public sealed record CameraMode(CameraPixelFormat Format, CameraSize? Size, FrameInterval? Interval)
{
    public CameraInput? Input { get; init; }
    public FrameIntervalRange? IntervalRange { get; init; }
}
public sealed record CameraProbe(CameraActiveFormat[] Active, CameraMode[] Choices)
{
    public CameraInput[] Inputs { get; init; } = [];
    public CameraInput? CurrentInput { get; init; }
}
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
        var aliases = DeviceAliases(deviceDirectory);
        foreach (var path in Directory.EnumerateFiles(deviceDirectory, "video*").Order(StringComparer.Ordinal))
        {
            if (!uint.TryParse(Path.GetFileName(path).AsSpan(5), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out _)) continue;
            cancellation.ThrowIfCancellationRequested();
            try
            {
                using var camera = OpenCaptureNode(path);
                if (camera != null) devices.Add(new(path, camera.Name)
                {
                    PreferredPath = aliases.GetValueOrDefault(Path.GetFullPath(path), path)
                });
            }
            catch (Win32Exception error) { errors.Add(new(path, error.Message)); }
        }
        return new([.. devices], [.. errors]);
    }

    private static readonly string[] AliasDirectories = ["by-id", "by-path"];

    internal static Dictionary<string, string> DeviceAliases(string deviceDirectory)
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string kind in AliasDirectories)
        {
            string directory = Path.Combine(deviceDirectory, "v4l", kind);
            if (!Directory.Exists(directory)) continue;
            try
            {
                foreach (string alias in Directory.GetFiles(directory).Order(StringComparer.Ordinal))
                {
                    try
                    {
                        if (File.ResolveLinkTarget(alias, returnFinalTarget: true) is { } target)
                            aliases.TryAdd(target.FullName, alias);
                    }
                    catch (IOException) { } // A device may disappear during discovery.
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return aliases;
    }

    [SupportedOSPlatform("linux")]
    public static V4l2Camera? OpenCaptureNode(string path) => OpenCaptureNode(path, false);

    [SupportedOSPlatform("linux")]
    internal static V4l2Camera? OpenCaptureNode(string path, bool writable)
    {
        if (IntPtr.Size != 8 || !BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("V4L2 capture requires a little-endian 64-bit Linux host.");
        var handle = OpenNode(path, writable);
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
        List<CameraInput> inputs = [];
        for (uint index = 0; ; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            VideoInput entry = new() { Index = index };
            if (!Read(fd, 26, ref entry)) break;
            inputs.Add(new(index, V4l2Io.Name(entry.Name)));
        }
        uint? indexReadback = inputs.Count > 0 ? ReadInput(fd) : null;
        var current = inputs.FirstOrDefault(input => input.Index == indexReadback);
        var active = ReadCurrent();
        var choices = ExpandModes(ReadFormats(cancellation), active, (code, size) => ReadIntervals(code, size, cancellation), current);
        return new(active, choices)
        {
            Inputs = [.. inputs],
            CurrentInput = current
        };
    }

    private static uint? ReadInput(SafeFileHandle handle)
    {
        uint current = 0;
        try { return Read(handle, 38, ref current, query: true) ? current : null; }
        catch (Win32Exception error) when (error.NativeErrorCode == 22) { return null; }
    }

    [SupportedOSPlatform("linux")]
    public static (CameraProbe Probe, string? RoutingError) Inspect(string path, uint? requestedInput, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string? failure = null;
        if (requestedInput is { } index)
        {
            try
            {
                using var writable = OpenCaptureNode(path, true) ?? throw new IOException(path);
                SelectInput(writable.fd, index);
                var probe = writable.Probe(cancellation);
                if (probe.CurrentInput?.Index == index) return (probe, null);
                failure = $"V4L2 no longer reports video input {index}.";
            }
            catch (Exception error) when (error is IOException or Win32Exception)
            {
                failure = error.Message;
            }
            cancellation.ThrowIfCancellationRequested();
        }
        using var camera = OpenCaptureNode(path) ?? throw new IOException(path);
        return (camera.Probe(cancellation), failure);
    }

    internal static void SelectInput(SafeFileHandle handle, uint index)
    {
        if (ReadInput(handle) == index) return;
        uint requested = index;
        if (!Read(handle, 39, ref requested) || ReadInput(handle) != index)
            throw new IOException($"V4L2 could not confirm video input {index}.");
    }

    internal static CameraMode[] ExpandModes(CameraPixelFormat[] formats, CameraActiveFormat[] active,
        Func<uint, CameraSize, FrameIntervalRange[]> readIntervals, CameraInput? input = null)
    {
        List<CameraMode> choices = [];
        foreach (var format in formats)
        {
            var current = active.FirstOrDefault(a => a.BufferType == format.BufferType && a.FourCc == format.FourCc);
            var sizes = format.Sizes.SelectMany(r => CameraModePresets.Sizes(r, current?.Size)).Distinct().ToList();
            if (sizes.Count == 0 && current != null) sizes.Add(current.Size);
            if (sizes.Count == 0) choices.Add(new(format, null, null) { Input = input });
            foreach (var size in sizes)
            {
                var actual = size == current?.Size ? current.Interval : null;
                var ranges = readIntervals(format.FourCc, size);
                var rates = ranges.SelectMany(r => CameraModePresets.Intervals(r, actual)).Distinct().ToList();
                if (rates.Count == 0) choices.Add(new(format, size, actual) { Input = input });
                else choices.AddRange(rates.Select(rate => new CameraMode(format, size, rate)
                {
                    Input = input,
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
