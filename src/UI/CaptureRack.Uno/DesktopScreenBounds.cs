using System.Runtime.InteropServices;
using Windows.Graphics;

namespace CaptureRack.Uno;

// AppWindow can move a Skia desktop window but Uno does not implement DisplayArea enumeration.
internal static class DesktopScreenBounds
{
    internal static IReadOnlyList<RectInt32> Read()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsScreens();
            if (OperatingSystem.IsMacOS()) return MacScreens();
            if (OperatingSystem.IsLinux()) return X11Screens();
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return [];
    }

    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, ref NativeRect rect, IntPtr context);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr context);

    private static List<RectInt32> WindowsScreens()
    {
        var screens = new List<RectInt32>();
        bool Add(IntPtr monitor, IntPtr dc, ref NativeRect r, IntPtr data)
        {
            screens.Add(new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            return true;
        }
        return EnumDisplayMonitors(0, 0, Add, 0) ? screens : [];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QuartzRect { public double X, Y, Width, Height; }

    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    [DllImport(CoreGraphics)]
    private static extern int CGGetActiveDisplayList(uint maximum, [Out] uint[]? ids, out uint count);
    [DllImport(CoreGraphics)]
    private static extern QuartzRect CGDisplayBounds(uint id);

    private static List<RectInt32> MacScreens()
    {
        if (CGGetActiveDisplayList(0, null, out uint count) != 0 || count == 0) return [];
        var ids = new uint[count];
        if (CGGetActiveDisplayList(count, ids, out count) != 0) return [];
        var screens = new List<RectInt32>();
        foreach (uint id in ids.Take((int)count))
        {
            var r = CGDisplayBounds(id);
            screens.Add(new((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height));
        }
        return screens.Distinct().ToList();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RandRMonitor
    {
        public nuint Atom;
        public int Primary, Automatic, Outputs, X, Y, Width, Height, WidthMm, HeightMm;
        public IntPtr OutputIds;
    }

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport("libX11.so.6")]
    private static extern nuint XDefaultRootWindow(IntPtr display);
    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);
    [DllImport("libXrandr.so.2")]
    private static extern IntPtr XRRGetMonitors(IntPtr display, nuint window, int active, out int count);
    [DllImport("libXrandr.so.2")]
    private static extern void XRRFreeMonitors(IntPtr monitors);

    private static List<RectInt32> X11Screens()
    {
        var display = XOpenDisplay(0);
        if (display == 0) return [];
        try
        {
            var data = XRRGetMonitors(display, XDefaultRootWindow(display), 1, out int count);
            if (data == 0) return [];
            try
            {
                var screens = new List<RectInt32>();
                int stride = Marshal.SizeOf<RandRMonitor>();
                for (int i = 0; i < count; ++i)
                {
                    var r = Marshal.PtrToStructure<RandRMonitor>(data + i * stride);
                    screens.Add(new(r.X, r.Y, r.Width, r.Height));
                }
                return screens;
            }
            finally { XRRFreeMonitors(data); }
        }
        finally { XCloseDisplay(display); }
    }
}
