using CaptureRack.Monitoring.Session;

namespace CaptureRack.SignalCapture;

public sealed record RfDeviceChoice(string Key, string Label, RfUsbDevice? Ddd, RtlSdrDevice? Rtl, bool Vga, bool File = false)
{
    public RfUsbProbeResult? Probe { get; init; }
    public RtlSdrCapabilities? Capabilities { get; init; }
}

public static class RfDeviceCatalog
{
    public const string PlaybackDeviceKey = "rf:playback";
    public static string BuildDddKey(string instanceId) => $"ddd:{instanceId}";
    public static string BuildRtlKey(uint index, string name) => $"rtl:{index}:{name}";
    public static RfDeviceChoice Playback(string label) => new(PlaybackDeviceKey, label, null, null, false, true);

    public static RfSourceKind SourceKind(RfDeviceChoice? choice) => choice switch
    {
        { File: true } => RfSourceKind.File,
        { Rtl: not null } => RfSourceKind.Rtl,
        { Ddd: not null } => RfSourceKind.Domesday,
        _ => RfSourceKind.None
    };

    // A temporary selection must not replace an absent saved receiver on the next settings write.
    public static (int Index, string? MissingKey) ResolveSelection(IReadOnlyList<RfDeviceChoice> devices,
        string? preferredKey, string? savedKey)
    {
        int index = ResolveSelectionIndex([.. devices.Select(device => device.Key)], preferredKey, savedKey);
        bool missing = index >= 0 && !string.IsNullOrWhiteSpace(savedKey) &&
            string.Equals(preferredKey, savedKey, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(devices[index].Key, savedKey, StringComparison.OrdinalIgnoreCase);
        return (index, missing ? savedKey : null);
    }

    public static bool CanCopyDiagnostics(RfDeviceChoice? device, string? discovery, string? telemetry) =>
        (device is { File: false } && !string.IsNullOrWhiteSpace(device.Label)) ||
        !string.IsNullOrWhiteSpace(discovery) || !string.IsNullOrWhiteSpace(telemetry);

    public static string DescribeDiagnostics(string? source, string? discovery, string? telemetry)
    {
        var lines = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(source)) lines.Add($"Source: {source}");
        if (!string.IsNullOrWhiteSpace(discovery)) lines.Add(discovery);
        if (!string.IsNullOrWhiteSpace(telemetry)) lines.Add(telemetry);
        return string.Join(Environment.NewLine, lines);
    }

    public static int ResolveSelectionIndex(IReadOnlyList<string> candidateKeys, string? preferredKey, string? savedKey)
    {
        if (candidateKeys.Count == 0)
            return -1;

        if (!string.IsNullOrWhiteSpace(preferredKey))
        {
            var idx = FindKey(candidateKeys, preferredKey);
            if (idx >= 0)
                return idx;
        }

        if (!string.IsNullOrWhiteSpace(savedKey))
        {
            var idx = FindKey(candidateKeys, savedKey);
            if (idx >= 0)
                return idx;
        }

        return 0;
    }

    private static int FindKey(IReadOnlyList<string> keys, string target)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            if (string.Equals(keys[i], target, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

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
                    errors.Add(() => $"{d.UsbId} 路 WinUSB required ({d.DriverService})");
                    continue;
                }
                string? version = d.VendorId == 0x1d50 ? "Legacy" : null;
                RfUsbProbeResult? probe = null;
                try
                {
                    probe = probeDomesday(d);
                    version ??= probe.FirmwareRelease;
                    if (probe.RecommendUsb3) errors.Add(() => $"{d.UsbId} 路 {probe.LinkSpeedHint} 路 {localize("RfUsbSpeedWarning")}");
                }
                catch (DomesdayIdentityException ex) { errors.Add(() => ex.Localize(localize)); }
                catch (IOException ex) { errors.Add(() => ex.Message); }
                catch (InvalidDataException ex) { errors.Add(() => ex.Message); }
                devices.Add(new(BuildDddKey(d.InstanceId),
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
                    devices.Add(new(BuildRtlKey(r.Index, r.Name),
                        r.Name, null, r, caps.SupportsManualVga) { Capabilities = caps });
                }
                catch (Exception ex) { errors.Add(() => ex.Message); }
            }
        }
        catch (Exception ex) { errors.Add(() => ex.Message); }
        if (devices.Count == 0) errors.Insert(0, () => localize("RfNoDevice"));
        devices.Add(Playback(localize("RfPlayback")));
        return (devices, errors);
    }
}
