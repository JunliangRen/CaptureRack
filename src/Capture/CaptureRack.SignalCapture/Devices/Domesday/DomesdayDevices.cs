namespace CaptureRack.SignalCapture;

public static class DomesdayDevices
{
    public static IReadOnlyList<RfUsbDevice> List() => OperatingSystem.IsWindows()
        ? WinUsbRfProbe.ListDevices() : LibUsbDevice.List();

    internal static string PathFor(RfUsbDevice device) => OperatingSystem.IsWindows()
        ? RfUsbDiscovery.GetInterfacePath(device.InstanceId) : device.InstanceId;

    internal static DomesdayTransport Open(string path)
    {
        DomesdaySession.CheckPath(path);
        return OperatingSystem.IsWindows() ? WinUsbDevice.Open(path) : LibUsbDevice.Open(path);
    }

    public static RfUsbProbeResult Probe(RfUsbDevice device)
    {
        var path = PathFor(device);
        using var usb = Open(path);
        return WinUsbRfProbe.ProbeOpened(device, path, usb);
    }
}
