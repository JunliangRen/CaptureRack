using CaptureRack.Camera;
using CaptureRack.Camera.Linux;
using CaptureRack.Camera.MacOS;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class AvCameraTests
{
    [Fact]
    public void LinuxDeviceAliasesPreferSerialThenPortAndFollowRenumberedNodes()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string path = root.FullName;
            string first = Path.Combine(path, "video2"), second = Path.Combine(path, "video7");
            File.WriteAllText(first, "");
            File.WriteAllText(second, "");
            string ids = Directory.CreateDirectory(Path.Combine(path, "v4l", "by-id")).FullName;
            string ports = Directory.CreateDirectory(Path.Combine(path, "v4l", "by-path")).FullName;
            string serial = Path.Combine(ids, "usb-model-serial-index0");
            string port = Path.Combine(ports, "pci-port-index0");
            File.CreateSymbolicLink(serial, "../../video2");
            File.CreateSymbolicLink(port, "../../video2");
            Assert.Equal(serial, V4l2Camera.DeviceAliases(path)[first]);
            File.Delete(serial);
            File.CreateSymbolicLink(serial, "../../video7");
            var aliases = V4l2Camera.DeviceAliases(path);
            Assert.Equal(port, aliases[first]);
            Assert.Equal(serial, aliases[second]);
        }
        finally { root.Delete(true); }
    }

    private const string Catalog = """
        {"access":3,"devices":[{"id":"cam:A","name":"Capture","active":1,
        "minDuration":[1001,30000],"maxDuration":[1001,30000],"formats":[
        {"index":0,"subtype":33,"width":720,"height":480,"ranges":[]},
        {"index":1,"subtype":846624121,"width":720,"height":480,"ranges":[
          [[1,60],[1,24]],[[0,0],[1,30]],[[1,24],[1,60]]]},
        {"index":2,"subtype":846624121,"width":720,"height":480,"ranges":[[[1,25],[1,25]]]}]}]}
        """;

    [Theory]
    [InlineData(0, CameraAccess.NotDetermined)]
    [InlineData(1, CameraAccess.Restricted)]
    [InlineData(2, CameraAccess.Denied)]
    public void AccessStateIsDistinctFromAnAuthorizedEmptyCatalog(int state, CameraAccess expected)
    {
        var catalog = AvCamera.Parse(Catalog.Replace("\"access\":3", $"\"access\":{state}"));
        Assert.Equal(expected, catalog.Access);
        Assert.Empty(catalog.Devices);
        var empty = AvCamera.Parse("""{"access":3,"devices":[]}""");
        Assert.Equal(CameraAccess.Authorized, empty.Access);
        Assert.Empty(empty.Devices);
    }

    [Theory]
    [InlineData("6400", "6400", 1, 1)]
    [InlineData("5005000000", "500000000", 1001, 100)]
    public void ReducesNativeTimeBeforeConvertingToPortableInterval(string value, string scale, uint n, uint d)
    {
        var json = Catalog.Replace("[1001,30000]", $"[{value},{scale}]");
        Assert.Equal(new FrameInterval(n, d), Assert.Single(AvCamera.Parse(json).Devices).MinimumActiveDuration);
    }

    [Fact]
    public void SelectsActiveFormatAndKeepsOnlyItsAdvertisedFrameIntervals()
    {
        var device = Assert.Single(AvCamera.Parse(Catalog).Devices);
        Assert.Equal("cam:A", device.Id);
        var view = CameraInspectorFormats.FromAvFoundation(device);
        var mode = Assert.Single(view.Active);
        Assert.Equal("2vuy", mode.Encoding);
        Assert.Equal(new FrameInterval(1001, 30000), mode.Interval);
        Assert.Equal(mode.Interval, view.Restore(null)?.Interval);
        Assert.Equal(mode.FormatId, view.Restore(null)?.FormatId);
        Assert.All(view.Choices.Where(m => m.FormatId == 1), choice =>
            Assert.True(new FrameIntervalRange(new(1, 60), new(1, 24)).Contains(choice.Interval!.Value)));
        var other = Assert.Single(view.Choices, m => m.FormatId == 2);
        Assert.Equal(other, view.Restore(other));
        Assert.Equal(mode.FormatId, view.Restore(other with { FormatId = 10 })?.FormatId);
        var unknown = Assert.Single(view.Choices, m => m.FormatId == 0);
        Assert.Null(unknown.Interval);
        Assert.Equal("0x00000021", unknown.Encoding);
    }

    [Fact]
    public void VariableActiveFrameRatePreservesTheRangeAndUsesTheActiveFormat()
    {
        var device = Assert.Single(AvCamera.Parse(Catalog).Devices) with
        {
            MinimumActiveDuration = new(1, 60),
            MaximumActiveDuration = new(1, 24)
        };
        var view = CameraInspectorFormats.FromAvFoundation(device);
        Assert.Null(Assert.Single(view.Active).Interval);
        Assert.Equal(new FrameIntervalRange(new(1, 60), new(1, 24)), view.Active[0].IntervalRange);
        Assert.Equal(device.ActiveFormatIndex, view.Restore(null)?.FormatId);
    }

    [Fact]
    public void ActiveFormatSurvivesMissingActiveFrameDurations()
    {
        var device = Assert.Single(AvCamera.Parse(Catalog).Devices) with
        {
            MinimumActiveDuration = null,
            MaximumActiveDuration = null
        };
        var formats = CameraInspectorFormats.FromAvFoundation(device);
        Assert.Null(Assert.Single(formats.Active).Interval);
        Assert.Equal(device.ActiveFormatIndex, formats.Restore(null)?.FormatId);
    }

    [Fact]
    public void SharedInspectorPreservesLinuxBufferTypeSizePixelCodeAndInterval()
    {
        var sizes = new CameraSizeRange(new(320, 240), new(1920, 1080), new(16, 8));
        var rates = new FrameIntervalRange(new(1, 60), new(1, 24));
        var original = new CameraMode(new(9, 42, "NM12", [sizes]), new(640, 480), new(1001, 30000)) { IntervalRange = rates };
        CameraProbe probe = new([new(9, 42, original.Size!.Value, original.Interval)], [original]);
        var view = CameraInspectorFormats.FromV4l2(probe);
        var picked = Assert.Single(view.Choices);
        Assert.Equal(picked, view.Restore(null));
        Assert.Equal(sizes, picked.SizeRange);
        Assert.Equal(rates, picked.IntervalRange);
        var request = picked.ToV4l2Mode();
        Assert.Equal(original.Format.BufferType, request.Format.BufferType);
        Assert.Equal(original.Format.FourCc, request.Format.FourCc);
        Assert.Equal(original.Size, request.Size);
        Assert.Equal(original.Interval, request.Interval);
    }

    [Fact]
    public void FailsOnUnknownAuthorizationValue() =>
        Assert.Throws<InvalidDataException>(() => AvCamera.Parse("""{"access":4,"devices":[]}"""));

    public static bool Mac => OperatingSystem.IsMacOS();

    [Trait("Category", "PlatformIntegration")]
    [Fact(Skip = "Reads AVFoundation from the macOS SDK.", SkipUnless = nameof(Mac))]
    public void ReadsActualMacCatalogWithoutRequestingCameraAccess()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var catalog = AvCamera.Discover();
        Assert.All(catalog.Devices, device =>
        {
            Assert.False(string.IsNullOrEmpty(device.Id));
            Assert.False(string.IsNullOrEmpty(device.Name));
            Assert.All(device.Modes, mode => Assert.True(mode.Size is { Width: > 0, Height: > 0 }));
        });
    }
}
