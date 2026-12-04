using CaptureRack.Camera.Linux;
using CaptureRack.Camera.MacOS;

namespace CaptureRack.Camera;

// Group identifies the capture pin/buffer type on Linux. AVFoundation reports one active format per device.
public sealed record CameraInspectorMode(uint Group, uint FormatId, uint PixelCode, string Encoding, CameraSize? Size,
    FrameInterval? Interval, CameraSizeRange? SizeRange = null, FrameIntervalRange? IntervalRange = null)
{
    public CameraInput? Input { get; init; }
    public CameraMode ToV4l2Mode() => new(new(Group, PixelCode, Encoding, []), Size, Interval) { Input = Input };
}

public sealed record CameraInspectorDevice(string Id, string Name);

public sealed record CameraInspectorFormats(CameraInspectorMode[] Active, CameraInspectorMode[] Choices)
{
    public static CameraInspectorFormats FromV4l2(CameraProbe probe)
    {
        var choices = probe.Choices.Select(m => new CameraInspectorMode(m.Format.BufferType, m.Format.FourCc,
            m.Format.FourCc, m.Format.Encoding, m.Size, m.Interval,
            m.Format.Sizes.FirstOrDefault(r => r.Minimum != r.Maximum && m.Size.HasValue && r.Contains(m.Size.Value)),
            m.IntervalRange)
        { Input = m.Input }).ToArray();
        return new([.. probe.Active.Select(a => new CameraInspectorMode(a.BufferType, a.FourCc, a.FourCc,
            choices.FirstOrDefault(m => m.PixelCode == a.FourCc)?.Encoding ?? $"0x{a.FourCc:X8}", a.Size, a.Interval))], choices);
    }

    public static CameraInspectorFormats FromAvFoundation(AvCameraDevice device)
    {
        var choices = device.Modes.Select(m => new CameraInspectorMode(0, m.FormatIndex, m.Subtype, FourCc(m.Subtype),
            m.Size, m.Interval, IntervalRange: m.Range?.Minimum == m.Range?.Maximum ? null : m.Range)).ToArray();
        var active = choices.FirstOrDefault(m => m.FormatId == device.ActiveFormatIndex);
        return new(active == null ? [] : [active with
        {
            Interval = device.MinimumActiveDuration == device.MaximumActiveDuration ? device.MinimumActiveDuration : null,
            IntervalRange = device.MinimumActiveDuration is { } min && device.MaximumActiveDuration is { } max &&
                min.CompareTo(max) < 0 ? new(min, max) : null
        }], choices);
    }

    public CameraInspectorMode? Restore(CameraInspectorMode? previous)
    {
        var retained = previous == null ? null : Choices.FirstOrDefault(m =>
            m.Group == previous.Group && m.FormatId == previous.FormatId && m.PixelCode == previous.PixelCode &&
            m.Size == previous.Size && m.Interval == previous.Interval);
        return retained ?? Choices.FirstOrDefault(choice => Active.Any(active =>
            choice.Group == active.Group && choice.FormatId == active.FormatId && choice.Size == active.Size &&
            (active.IntervalRange is { } range
                ? choice.Interval is { } rate && range.Contains(rate)
                : active.Interval == null || choice.Interval == active.Interval)));
    }

    private static string FourCc(uint value)
    {
        if (value is 24 or 32) return CameraVideoStream.AppleEncoding(value)!;
        Span<char> text = stackalloc char[4];
        for (int i = 0; i < text.Length; i++)
        {
            char c = (char)((value >> (24 - i * 8)) & 255);
            if (c is < ' ' or > '~') return $"0x{value:X8}";
            text[i] = c;
        }
        return new string(text);
    }
}
