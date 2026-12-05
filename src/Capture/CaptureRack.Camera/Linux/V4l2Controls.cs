using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using static CaptureRack.Camera.Linux.V4l2Io;

namespace CaptureRack.Camera.Linux;

[SupportedOSPlatform("linux")]
public static class V4l2Controls
{
    // videodev2.h and v4l2-controls.h. Exposure uses a menu, focus and white balance use boolean switches.
    private const uint UserBase = 0x00980900, CameraBase = 0x009a0900;
    private const uint Disabled = 1, Grabbed = 2, ReadOnly = 4, Inactive = 16, WriteOnly = 64;
    private sealed record Property(string Id, uint Value, uint Mode = 0, bool ExposureMenu = false);
    private static readonly Property[] Properties =
    [
        new("Exposure", CameraBase + 2, CameraBase + 1, true), new("Focus", CameraBase + 10, CameraBase + 12),
        new("WhiteBalance", UserBase + 26, UserBase + 12), new("Zoom", CameraBase + 13),
        new("Pan", CameraBase + 8), new("Tilt", CameraBase + 9), new("Iris", CameraBase + 17),
        new("Brightness", UserBase), new("Contrast", UserBase + 1), new("Saturation", UserBase + 2),
        new("Sharpness", UserBase + 27), new("Hue", UserBase + 3), new("Gamma", UserBase + 16),
        new("Gain", UserBase + 19, UserBase + 18), new("BacklightCompensation", UserBase + 28)
    ];

    [StructLayout(LayoutKind.Sequential)]
    private struct Query
    {
        public uint Id, Type;
        public Bytes32 Name;
        public int Minimum, Maximum, Step, Default;
        public uint Flags, Reserved1, Reserved2;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Menu { public uint Id, Index; public Bytes32 Name; public uint Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Control { public uint Id; public int Value; }

    public static CameraProperty[] Access(string path, CameraPropertyChange? change, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var fd = OpenNode(path, writable: change != null);
        return Access(fd, change, cancellation);
    }

    internal static CameraProperty[] Access(SafeFileHandle fd, CameraPropertyChange? change, CancellationToken cancellation)
    {
        if (change != null)
        {
            cancellation.ThrowIfCancellationRequested();
            var property = Array.Find(Properties, p => p.Id == change.Id);
            if (property == null || Describe(fd, property) is not { } current)
                throw new NotSupportedException(change.Id);
            var view = current.View;
            if (change.Automatic ? !view.SupportsAuto : !view.AcceptsManualValue(change.Value))
                throw new ArgumentOutOfRangeException(nameof(change));
            int? target = change.Automatic ? current.Auto : current.Manual;
            bool switchMode = target.HasValue && target != current.Mode;
            if (switchMode) Set(fd, property.Mode, target!.Value);
            try
            {
                // Leaving automatic mode can change the driver's manual value.
                if (!change.Automatic && (switchMode || view.Value != change.Value)) Set(fd, property.Value, change.Value);
            }
            catch (Exception writeError) when (switchMode)
            {
                try { Set(fd, property.Mode, current.Mode!.Value); }
                catch (Exception restoreError) { throw new AggregateException(writeError, restoreError); }
                throw;
            }
        }
        List<CameraProperty> result = [];
        foreach (var property in Properties)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Describe(fd, property) is { } entry) result.Add(entry.View);
        }
        return [.. result];
    }

    private sealed record Entry(CameraProperty View, int? Mode, int? Auto, int? Manual);

    private static Entry? Describe(SafeFileHandle fd, Property property)
    {
        if (!TryQuery(fd, property.Value, out var range) || range.Type is not (1 or 2) ||
            (range.Flags & (ReadOnly | Grabbed)) != 0 || !TryGet(fd, property.Value, out int value)) return null;
        int? mode = null, auto = null, manual = null;
        bool canManual = (range.Flags & Inactive) == 0;
        if (property.Mode != 0 && TryQuery(fd, property.Mode, out var selector) && TryGet(fd, property.Mode, out int current))
        {
            mode = current;
            bool writable = (selector.Flags & (Inactive | ReadOnly | Grabbed)) == 0;
            if (property.ExposureMenu && selector.Type == 3)
            {
                // Preserve shutter/aperture priority when the requested exposure mode is already active.
                int? Mode(int preferred, int alternative)
                {
                    if (current == preferred || current == alternative) return current;
                    if (!writable) return null;
                    return HasMenu(fd, property.Mode, preferred) ? preferred :
                        HasMenu(fd, property.Mode, alternative) ? alternative : null;
                }
                auto = Mode(0, 3);
                manual = Mode(1, 2);
            }
            else if (!property.ExposureMenu && selector.Type == 2)
            {
                auto = writable || current == 1 ? 1 : null;
                manual = writable || current == 0 ? 0 : null;
            }
            canManual = manual.HasValue && (canManual || current != manual);
        }
        if (!canManual && auto == null) return null;
        return new(new(property.Id, range.Minimum, range.Maximum, Math.Max(1, range.Step), range.Default, value,
            auto.HasValue, canManual, mode.HasValue && auto == mode)
        {
            IsToggle = range.Type == 2 || (property.Id == "BacklightCompensation" && range.Minimum == 0 && range.Maximum == 1)
        }, mode, auto, manual);
    }

    private static bool TryQuery(SafeFileHandle fd, uint id, out Query query)
    {
        query = new() { Id = id };
        return Read(fd, 36, ref query) && (query.Flags & (Disabled | WriteOnly)) == 0;
    }

    private static bool HasMenu(SafeFileHandle fd, uint id, int index)
    {
        Menu menu = new() { Id = id, Index = (uint)index };
        return Read(fd, 37, ref menu);
    }

    private static bool TryGet(SafeFileHandle fd, uint id, out int value)
    {
        Control control = new() { Id = id };
        bool ok = Read(fd, 27, ref control);
        value = control.Value;
        return ok;
    }

    private static void Set(SafeFileHandle fd, uint id, int value)
    {
        Control control = new() { Id = id, Value = value };
        if (!Read(fd, 28, ref control)) throw new IOException($"V4L2 rejected control 0x{id:X8} value {value}.");
    }
}
