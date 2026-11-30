using CaptureRack.Audio;
using CaptureRack.Uno;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class UnoSpeakerPreferencesTests
{
    [Fact]
    public void DeviceDisappearingAndReturningRetainsThePinnedIdAndName()
    {
        var pinned = new UnoSpeakerPreferences { DeviceId = "usb-1", DeviceName = "USB headphones" };
        var (missing, unavailable) = PlaybackDeviceChoices.Create([], pinned.DeviceId, pinned.DeviceName,
            "System default", "{0} (unavailable)");
        Assert.Equal([new("", "System default"), new("usb-1", "USB headphones (unavailable)")],
            missing);
        Assert.Same(missing[1], unavailable);
        PlaybackDevice[] endpoints = [new("usb-2", "USB headphones"), new("usb-1", "Renamed headphones")];
        var (restored, selected) = PlaybackDeviceChoices.Create(endpoints, pinned.DeviceId, pinned.DeviceName,
            "System default", "{0} (unavailable)");
        Assert.Equal([new("", "System default"), .. endpoints], restored);
        Assert.Same(endpoints[1], selected);
        var (defaults, system) = PlaybackDeviceChoices.Create([], "", "", "系统默认", "不可用 · {0}");
        Assert.Same(Assert.Single(defaults), system);
        Assert.Equal("系统默认", system.Name);
        Assert.Equal("不可用 · uid", PlaybackDeviceChoices.Create([], "uid", "", "系统默认", "不可用 · {0}").Selected.Name);
    }

    [Theory]
    [InlineData("", "", false, 0.8, false)]
    [InlineData("pulse-studio", "Studio", true, 0.19, false)]
    [InlineData("coreaudio-uid", "Monitor", true, 1.0, true)]
    public void EndpointGainMuteAndPreferredMultichannelRouteSurviveRestart(
        string id, string name, bool enabled, double gain, bool downmix)
    {
        var folder = Directory.CreateTempSubdirectory("capturerack-speaker-preferences-");
        try
        {
            var path = Path.Combine(folder.FullName, "preferences.json");
            var store = UnoSpeakerPreferences.Store(path);
            var defaults = store.Load();
            Assert.False(defaults.AudioMonitorEnabled);
            Assert.Equal(0.8, defaults.AudioMonitorVolume);
            Assert.Equal("", defaults.DeviceId);
            var configured = defaults with
            {
                AudioMonitorEnabled = enabled,
                AudioMonitorVolume = gain,
                DeviceId = id,
                DeviceName = name,
                Route = downmix ? AudioMonitorRoute.Downmix : AudioMonitorRoute.Pair(3)
            };
            store.Save(configured);
            var restored = UnoSpeakerPreferences.Store(path).Load();
            Assert.Equal(configured, restored);
            Assert.Equal(AudioMonitorRoute.Default, restored.Route.ClampForChannels(2));
            Assert.Equal(configured.Route, restored.Route.ClampForChannels(8));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(-5, -2, 0, 0)]
    [InlineData(8, 60, 1, AudioMonitorRoute.MaxSupportedPairs - 1)]
    public void ExplicitJsonNullsAndOutOfRangeValuesYieldUsablePreferences(int gain, int pair,
        double expectedGain, int expectedPair)
    {
        var store = UnoSpeakerPreferences.Store(Path.Combine(Path.GetTempPath(), "unused-preferences.json"));
        using var json = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            DeviceId = (string?)null,
            DeviceName = (string?)null,
            AudioMonitorVolume = gain,
            Route = new { Mode = 100, PairIndex = pair }
        }));
        var profile = store.Read(json);
        Assert.Equal("", profile.DeviceId);
        Assert.Equal("", profile.DeviceName);
        Assert.Equal(expectedGain, profile.AudioMonitorVolume);
        Assert.Equal(AudioMonitorRoute.Pair(expectedPair), profile.Route);
    }

    [Theory]
    [InlineData("1e400")]
    [InlineData("-1e400")]
    public void OversizedJsonNumbersAreSafeToChangeAndSave(string exponent)
    {
        var folder = Directory.CreateTempSubdirectory("capturerack-speaker-recovery-");
        try
        {
            var path = Path.Combine(folder.FullName, "preferences.json");
            File.WriteAllText(path, $$"""{"SplitPreviewRatio":{{exponent}},"AudioMonitorVolume":{{exponent}},"DeviceId":"pinned"}""");
            var store = UnoSpeakerPreferences.Store(path);
            var restored = store.Load();
            var defaults = new UnoSpeakerPreferences();
            Assert.Equal(defaults.SplitPreviewRatio, restored.SplitPreviewRatio);
            Assert.Equal(defaults.AudioMonitorVolume, restored.AudioMonitorVolume);
            store.Save(restored with { AudioMonitorEnabled = true });
            var updated = store.Load();
            Assert.True(updated.AudioMonitorEnabled);
            Assert.Equal("pinned", updated.DeviceId);
        }
        finally { folder.Delete(recursive: true); }
    }
}
