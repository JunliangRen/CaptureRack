namespace CaptureRack.SignalCapture;

public sealed record RfDeviceChoice(string Key, string Label, RfUsbDevice? Ddd, RtlSdrDevice? Rtl, bool Vga, bool File = false)
{
    public RfUsbProbeResult? Probe { get; init; }
    public RtlSdrCapabilities? Capabilities { get; init; }
}

public static class RfDeviceCatalog
{
    public static (List<RfDeviceChoice> Devices, List<Func<string>> Messages) Discover(Func<string, string> localize) =>
        Discover(localize, DomesdayDevices.List, DomesdayDevices.Probe, RtlSdrProbe.List, RtlSdrProbe.Probe);

    internal static (List<RfDeviceChoice>, List<Func<string>>) Discover(Func<string, string> localize,
        Func<IReadOnlyList<RfUsbDevice>> listDomesday, Func<RfUsbDevice, RfUsbProbeResult> probeDomesday,
        Func<IReadOnlyList<RtlSdrDevice>> listRtl, Func<uint, RtlSdrCapabilities> probeRtl)
    {
        List<RfDeviceChoice> devices = [];
        List<Func<string>> errors = [];
        try
        {
            foreach (var d in listDomesday())
            {
                if (OperatingSystem.IsWindows() && !d.WinUsbBound)
                {
                    errors.Add(() => $"{d.UsbId} · WinUSB required ({d.DriverService})");
                    continue;
                }
                string? version = d.VendorId == 0x1d50 ? "Legacy" : null;
                RfUsbProbeResult? probe = null;
                try
                {
                    probe = probeDomesday(d);
                    version ??= probe.FirmwareRelease;
                    if (probe.RecommendUsb3) errors.Add(() => $"{d.UsbId} · {probe.LinkSpeedHint} · {localize("RfUsbSpeedWarning")}");
                }
                catch (DomesdayIdentityException ex) { errors.Add(() => ex.Localize(localize)); }
                catch (IOException ex) { errors.Add(() => ex.Message); }
                catch (InvalidDataException ex) { errors.Add(() => ex.Message); }
                devices.Add(new($"ddd:{d.InstanceId}",
                    version is null ? d.Model : $"{d.Model} {version}", d, null, false) { Probe = probe });
            }
        }
        catch (Exception ex) { errors.Add(() => ex.Message); }
        try
        {
            foreach (var r in listRtl())
            {
                try
                {
                    var caps = probeRtl(r.Index);
                    devices.Add(new($"rtl:{r.Index}:{r.Name}",
                        r.Name, null, r, caps.SupportsManualVga) { Capabilities = caps });
                }
                catch (Exception ex) { errors.Add(() => ex.Message); }
            }
        }
        catch (Exception ex) { errors.Add(() => ex.Message); }
        if (devices.Count == 0) errors.Insert(0, () => localize("RfNoDevice"));
        devices.Add(new("rf:playback", localize("RfPlayback"), null, null, false, true));
        return (devices, errors);
    }
}
