using System.Runtime.InteropServices;
using CaptureRack.DeckLink;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class UnixDeckLinkCatalogTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void DistinguishesUnavailableRuntimeFromAnEmptyIterator(int status, bool missing)
    {
        var result = UnixDeckLinkCatalog.Read((out uint version, UnixDeckLinkCatalog.DeviceCallback _,
            UnixDeckLinkCatalog.ModeCallback _) =>
        { version = 0x10050000; return status; });
        Assert.Equal(missing ? (uint?)null : 0x10050000u, result.ApiVersion);
        Assert.Empty(result.Inputs);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void MapsSdkRoutingFormatsAndOptionalLockForTheCurrentInput(int locked, bool? expected)
    {
        var name = Marshal.StringToCoTaskMemUTF8("測試 SDI");
        try
        {
            var result = UnixDeckLinkCatalog.Read((out uint version, UnixDeckLinkCatalog.DeviceCallback device,
                UnixDeckLinkCatalog.ModeCallback mode) =>
            {
                version = 0x10050000;
                var row = new UnixDeckLinkCatalog.DeviceRow
                {
                    HasId = 1,
                    PersistentId = 0,
                    HasInput = 1,
                    VideoMask = 3,
                    CurrentVideo = 2,
                    AudioMask = 17,
                    CurrentAudio = 16,
                    MaxChannels = 16,
                    VancMapping = 1,
                    DetectsFormat = 1,
                    AnalogFlags = 1,
                    AudioGain = 1,
                    Locked = locked
                };
                Assert.Equal(1, device(in row, name));
                Assert.Equal(1, mode(2, (uint)CapturePixelFormat.V210, 7, 720, 576, 1, 25, 9, name));
                Assert.Equal(1, mode(1, (uint)CapturePixelFormat.Uyvy, 8, 1280, 720, 1001, 60000, 0, name));
                var output = new UnixDeckLinkCatalog.DeviceRow { HardwareEncoder = 1, Locked = -1 };
                Assert.Equal(1, device(in output, name));
                return 0;
            });
            var snapshot = result.Inputs[0];
            Assert.Equal(expected, snapshot.ActiveInputLocked);
            var selected = snapshot.Device.VideoSources.Single(v => v.Id == 2);
            Assert.Equal(expected, snapshot.LockFor(selected));
            Assert.Equal(expected, snapshot.LockFor(selected with { Name = "当前输入" }));
            Assert.Null(snapshot.LockFor(snapshot.Device.VideoSources.First(v => v.Id != selected.Id) with { Name = selected.Name }));
            Assert.Null(snapshot.LockFor(null));
            Assert.Null(result.Inputs[1].LockFor(selected with { Id = 0 }));
            var device = snapshot.Device;
            Assert.Equal("測試 SDI", device.Name);
            Assert.Equal(0L, device.PersistentId);
            Assert.Equal("HDMI", device.VideoInput);
            Assert.Equal("Analog RCA", device.AudioInput);
            Assert.Equal(new uint[] { 1, 16 }, device.AudioSources.Select(s => s.Id));
            Assert.Equal(16, device.MaxAudioChannels);
            Assert.True(device.HasVideoInput && device.SupportsFormatDetection && device.SupportsVancInputMapping);
            Assert.Equal(new AnalogInputCapabilities(true, false, true), device.AnalogCapabilities);
            var inputMode = Assert.Single(device.Modes);
            Assert.Equal(new VideoMode(7, "測試 SDI", 720, 576, 1, 25, 9), inputMode);
            Assert.Equal(inputMode, Assert.Single(device.VideoSources[1].TenBitModes));
            Assert.Empty(device.VideoSources[0].TenBitModes);
            Assert.Empty(device.VideoSources[1].EightBitModes);
            Assert.Equal(8u, Assert.Single(device.VideoSources[0].EightBitModes).Id);
            Assert.Null(result.Inputs[1].Device.PersistentId);
            Assert.True(result.Inputs[1].Device.HasHardwareEncoderInput);
            Assert.False(result.Inputs[1].Device.HasVideoInput);
            Assert.Equal(1, result.Inputs[1].Device.Index);
        }
        finally { Marshal.FreeCoTaskMem(name); }
    }

    [Fact]
    public void FailedEnumerationNeverPublishesAPartialCatalog()
    {
        Assert.Throws<IOException>(() => UnixDeckLinkCatalog.Read((out uint version,
            UnixDeckLinkCatalog.DeviceCallback device, UnixDeckLinkCatalog.ModeCallback _) =>
        {
            version = 1;
            var row = new UnixDeckLinkCatalog.DeviceRow();
            Assert.Equal(0, device(in row, IntPtr.Zero));
            return 0;
        }));
        Assert.Throws<IOException>(() => UnixDeckLinkCatalog.Read((out uint version,
            UnixDeckLinkCatalog.DeviceCallback _, UnixDeckLinkCatalog.ModeCallback _) =>
        { version = 1; return -1; }));
    }

    [Fact]
    public void UnixBuildLoadsPackagedBridgeAndQueriesInstalledRuntime()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var result = UnixDeckLinkCatalog.Discover();
        if (result.ApiVersion == null) Assert.Empty(result.Inputs);
        else Assert.NotEqual(0u, result.ApiVersion);
    }
}
