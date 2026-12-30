using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.Recording;
using CaptureRack.Uno;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class UnoSpeakerPreferencesTests
{
    [Theory]
    [InlineData("{}", false)]
    [InlineData("""{"CustomEncoding":{"Output":0}}""", false)]
    [InlineData("""{"CustomEncoding":{"Output":2,"VideoKbps":1000001}}""", false)]
    [InlineData("{\"CustomEncoding\":null}", false)]
    [InlineData("{\"SoftwareEncoding\":true,\"CustomEncoding\":{\"Output\":999}}", true)]
    public void MissingOrUnknownEncodingKeepsUsableDefaults(string json, bool software)
    {
        var store = UnoSpeakerPreferences.Store("unused.json");
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        var saved = store.Read(stream);
        Assert.Equal(software, saved.SoftwareEncoding);
        Assert.Null(saved.Camera);
        Assert.Null(saved.FireWire);
        Assert.Null(saved.DeckLink);
        Assert.Equal(RecordingOutput.Ffv1, saved.CustomEncoding.Output);
        Assert.Equal(RecordingAudioCodec.Flac8, saved.CustomEncoding.AudioCodec);
    }

    [Theory]
    [InlineData(RecordingAudioCodec.Pcm)]
    [InlineData(RecordingAudioCodec.Flac8)]
    [InlineData(RecordingAudioCodec.Aac320)]
    [InlineData(RecordingAudioCodec.Mp2384)]
    public void StoredAudioChoiceSurvivesNativeOutputAndChannelFallback(RecordingAudioCodec audio)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { SoftwareEncoding = false, CustomEncoding = new { Output = 1, AudioCodec = (int)audio } });
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        var saved = UnoSpeakerPreferences.Store("unused.json").Read(stream);
        Assert.False(saved.SoftwareEncoding);
        Assert.Equal(audio, saved.CustomEncoding.AudioCodec);
        var preference = RecordingEncodingRules.RestoreAudioPreference(saved.CustomEncoding.Output, saved.CustomEncoding.AudioCodec);
        Assert.Equal(audio == RecordingAudioCodec.Mp2384 ? RecordingAudioCodec.Pcm : audio,
            RecordingEncodingRules.ReadSelection(RecordingOutput.Ffv1, preference, 8, 48000, "", "", false).Encoding.AudioCodec);
        Assert.Equal(audio, RecordingEncodingRules.ReadSelection(RecordingOutput.Ffv1, preference, 2, 48000, "", "", false).Encoding.AudioCodec);
    }

    [Theory]
    [InlineData("zh-Hans", "Dark", true)]
    [InlineData("ja", "Light", false)]
    [InlineData("en", "System", true)]
    public void SavingAppearanceRetainsCustomEncodingAndPinnedDevice(string language, string theme, bool software)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var store = UnoSpeakerPreferences.Store(Path.Combine(root.FullName, "preferences.json"));
            var saved = new UnoSpeakerPreferences
            {
                DeviceId = "device",
                CaptureBackendId = "windows.signalcapture",
                Rf = new()
                {
                    DeviceKey = "ddd:usb", FormatIndex = 2, DddRateMsps = 10, Sw401 = "0100", TestRamp = true,
                    RtlModeIndex = 1, RtlFrequencyHz = 1_550_000, RtlCustomFrequency = true, RtlSampleRateHz = 1_150_000,
                    RtlCustomRate = true, RtlVgaIndex = 4, PreviewTypeIndex = 4, PalPreview = true, VhsStandardIndex = 1,
                    VhsProfileIndex = 2, BetaProfileIndex = 3, PreviewDecodeThreads = 3, Ac3DelayMs = 220,
                    BetaMonitorAudio = false, LdTrackIndex = 3, FieldViewIndex = 1, FullRaster = true, CvbsRestore = true
                },
                RecordingLabel = "巻 03",
                OutputFolder = Path.Combine(root.FullName, "磁带 A"),
                TestSignalScenario = "MultiChannel",
                DeckLink = new() { DeviceId = 0, DeviceName = "SDI", VideoSource = 1, AudioSource = 2,
                    ModeSelected = true, ModeId = null, AudioChannels = 16, AnalogAudioGainOverride = true,
                    AnalogAudioGainLeftDb = -4, VancInput = new(true, 18, 20, 0) },
                FireWire = new() { DeviceId = "simulate:hdv-192" },
                Camera = new()
                {
                    DeviceId = "capture",
                    PinId = "Video",
                    VideoFormatIndex = 3,
                    Width = 720,
                    Height = 576,
                    FramesPerSecond = 25,
                    Encoding = "YUY2",
                    AudioFormatIndex = -1,
                    AudioDeviceId = "input-a",
                    VideoInputIndex = 2
                },
                SoftwareEncoding = software,
                InspectorPinned = software,
                CustomEncoding = new(CaptureRack.Recording.RecordingOutput.Mpeg2, 15000, "4", true,
                    CaptureRack.Recording.RecordingAudioCodec.Mp2384),
                LanguageOverride = language,
                Theme = theme
            };
            store.Save(saved);
            Assert.Equal(saved, store.Load());
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("{}", "", "", "Normal", null)]
    [InlineData("""{"OutputFolder":null,"RecordingLabel":null,"TestSignalScenario":null}""", "", "", "Normal", null)]
    [InlineData("""{"OutputFolder":"  /mnt/磁带 A  ","RecordingLabel":"  卷 2  ","TestSignalScenario":"TimingFaults","CaptureBackendId":"linux.v4l2"}""",
        "/mnt/磁带 A", "卷 2", "TimingFaults", "linux.v4l2")]
    public void RestoreCaptureDestinationAndScenario(string json, string folder, string label, string scenario, string? source)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        var settings = UnoSpeakerPreferences.Store("unused.json").Read(stream);
        Assert.Equal((folder, label, scenario, source),
            (settings.OutputFolder, settings.RecordingLabel, settings.TestSignalScenario, settings.CaptureBackendId));
    }

    [Theory]
    [InlineData(null, null, false, "A", false)]
    [InlineData("B", null, false, "B", false)]
    [InlineData("B", "A", true, "B", false)]
    [InlineData("C", "A", true, "A", true)]
    [InlineData("B", "A", false, "A", false)]
    public void CameraDiscoveryPreservesTheRequestedDevice(string? saved, string? current, bool wasFallback, string selected, bool fallback)
    {
        var target = DirectShowSettingsResolver.ResolveRefreshTargetDeviceId(new() { DeviceId = saved }, current, wasFallback);
        Assert.Equal(selected, DirectShowSettingsResolver.SelectDevice(["A", "B"], id => id, target,
            StringComparison.Ordinal, out var actualFallback));
        Assert.Equal(fallback, actualFallback);
    }

    [Theory]
    [InlineData("usb:B", StringComparison.Ordinal, true)]
    [InlineData("usb:B", StringComparison.OrdinalIgnoreCase, false)]
    public void CameraDeviceIdsUseTheirBackendComparison(string saved, StringComparison comparison, bool fallback)
    {
        Assert.Equal(fallback ? "first" : "usb:b", DirectShowSettingsResolver.SelectDevice(
            ["first", "usb:b"], id => id, saved, comparison, out var actual));
        Assert.Equal(fallback, actual);
        Assert.Null(DirectShowSettingsResolver.SelectDevice(Array.Empty<string>(), id => id, saved, comparison, out actual));
        Assert.True(actual);
    }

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
