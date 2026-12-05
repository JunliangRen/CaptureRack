using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CaptureRack.Core.Settings;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DesktopSettingsTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("capturerack-settings-");
    private string FilePath => Path.Combine(root.FullName, "配置", "settings.json");

    // This host keeps backend sections opaque and can still update any shared preference.
    private sealed record TestProfile : DesktopPreferences
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement> Other { get; init; } = [];
    }

    private SettingsFile<TestProfile> FileStore() => new(FilePath, element => element.Deserialize<TestProfile>()!);

    [Fact]
    public void MissingFileAndMissingFolderUseCurrentDefaultsWithoutWriting()
    {
        var store = FileStore();
        CheckDefaults(store.Load());
        var (profile, error) = store.LoadForStartup();
        CheckDefaults(profile);
        Assert.Null(error);
        Assert.False(Directory.Exists(Path.GetDirectoryName(FilePath)));
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        CheckDefaults(store.Load());
        Assert.False(File.Exists(FilePath));
    }

    private static void CheckDefaults(TestProfile p)
    {
        Assert.Null(p.LanguageOverride);
        Assert.Equal(("System", "Split", 0.63, true), (p.Theme, p.WorkspaceLayout, p.SplitPreviewRatio, p.InspectorPinned));
        Assert.Equal((false, false, "BobWeave", "Auto", "Auto"),
            (p.ShowSafeArea, p.ShowNtsc480Guide, p.PreviewDeinterlace, p.PreviewAspectRatio, p.PreviewColorMatrix));
        Assert.Equal(("Luma", "Code", false, 0.8), (p.ScopeWaveformMode, p.ScopeLumaScale, p.AudioMonitorEnabled, p.AudioMonitorVolume));
    }

    [Fact]
    public void UpdatePreferencesKeepsOpaqueHostSectionsAndStableSettingNames()
    {
        const string json = """
            {"DeckLink":{"VancInput":{"Enabled":true,"Line2":0}},"Device":"设备","Unused":[1,null,true],
             "AudioOutputDeviceId":"host:endpoint","PreviewAspectRatio":"Ratio16x9","LanguageOverride":"zh-Hant","ShowSafeArea":true}
            """;
        var store = FileStore();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var first = store.Read(stream);
        Assert.Equal(("Ratio16x9", "zh-Hant", true), (first.PreviewAspectRatio, first.LanguageOverride, first.ShowSafeArea));
        store.Save(first with { AudioMonitorVolume = 0.25, ScopeWaveformMode = "RgbParade" });
        var second = store.Load();
        Assert.Equal((0.25, "RgbParade"), (second.AudioMonitorVolume, second.ScopeWaveformMode));
        Assert.Equal("zh-Hant", second.LanguageOverride);
        foreach (var (key, value) in first.Other)
            Assert.True(JsonElement.DeepEquals(value, second.Other[key]));

        var text = File.ReadAllText(FilePath);
        Assert.EndsWith("\r\n", text);
        Assert.DoesNotContain('\r', text.Replace("\r\n", "", StringComparison.Ordinal));
        Assert.DoesNotContain('\n', text.Replace("\r\n", "", StringComparison.Ordinal));
        Assert.Equal(Encoding.UTF8.GetBytes(text), File.ReadAllBytes(FilePath));
        Assert.Equal([FilePath], Directory.GetFiles(Path.GetDirectoryName(FilePath)!));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"AudioMonitorVolume":"bad"}""")]
    public void CorruptOrInvalidExistingFileIsReportedAndPreserved(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, json);
        Assert.ThrowsAny<JsonException>(() => FileStore().Load());
        var (profile, failure) = FileStore().LoadForStartup();
        CheckDefaults(profile);
        Assert.IsType<JsonException>(failure, exactMatch: false);
        Assert.Equal(json, File.ReadAllText(FilePath));
    }

    [Fact]
    public void StartupUsesTheStoredProfileAndPropagatesUnexpectedMigrationFailures()
    {
        var store = FileStore();
        store.Save(new TestProfile { Theme = "Dark" });
        var (profile, error) = store.LoadForStartup();
        Assert.Equal("Dark", profile.Theme);
        Assert.Null(error);
        var brokenMigration = new SettingsFile<TestProfile>(FilePath, _ => throw new InvalidOperationException("migration"));
        Assert.Throws<InvalidOperationException>(() => brokenMigration.LoadForStartup());
    }

    [Fact]
    public void LoadingReturnsItsSnapshotWhileAnotherHostPublishesNewSettings()
    {
        var writer = FileStore();
        writer.Save(new TestProfile { Theme = "Dark" });
        var reader = new SettingsFile<TestProfile>(FilePath, original =>
        {
            writer.Save(new TestProfile { Theme = "Light" });
            return original.Deserialize<TestProfile>()!;
        });

        Assert.Equal("Dark", reader.Load().Theme);
        Assert.Equal("Light", writer.Load().Theme);
        Assert.Equal([FilePath], Directory.GetFiles(Path.GetDirectoryName(FilePath)!));
    }

    [Fact]
    public void ExternalReaderKeepsItsSnapshotAndAFailedSaveLeavesNoTemporaryFiles()
    {
        var store = FileStore();
        var dark = new TestProfile { Theme = "Dark" };
        var light = new TestProfile { Theme = "Light" };
        store.Save(dark);
        using (var reader = File.OpenRead(FilePath))
        {
            if (OperatingSystem.IsWindows())
            {
                var error = Record.Exception(() => store.Save(light));
                Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
                Assert.Equal(store.Serialize(dark), File.ReadAllText(FilePath));
            }
            else
            {
                store.Save(light);
                Assert.Equal(store.Serialize(light), File.ReadAllText(FilePath));
            }
            Assert.Equal("Dark", store.Read(reader).Theme);
            Assert.Equal([FilePath], Directory.GetFiles(Path.GetDirectoryName(FilePath)!));
        }
        store.Save(light);
        Assert.Equal(store.Serialize(light), File.ReadAllText(FilePath));
    }

    [Fact]
    public void FailedSaveKeepsPreviousDocumentAndLeavesNoPartialFile()
    {
        var store = FileStore();
        store.Save(new TestProfile { Theme = "Dark" });
        var previous = File.ReadAllBytes(FilePath);
        Assert.Throws<ArgumentException>(() => store.Save(new TestProfile { AudioMonitorVolume = double.NaN }));
        Assert.Equal(previous, File.ReadAllBytes(FilePath));
        Assert.Equal([FilePath], Directory.GetFiles(Path.GetDirectoryName(FilePath)!));
        store.Save(new TestProfile { Theme = "Light" });
        Assert.Equal("Light", store.Load().Theme);
    }

    [Fact]
    public void MissingMigrationInputPropagatesWhenTheSettingsFileExists()
    {
        FileStore().Save(new TestProfile());
        var store = new SettingsFile<TestProfile>(FilePath, _ => throw new FileNotFoundException("Missing host profile"));
        var error = Assert.Throws<FileNotFoundException>(() => store.Load());
        Assert.Equal("Missing host profile", error.Message);
        var (profile, failure) = store.LoadForStartup();
        CheckDefaults(profile);
        Assert.Equal(error.Message, Assert.IsType<FileNotFoundException>(failure).Message);
    }

    [Fact]
    public void FailedReplacementCleansTemporaryFileAndPreservesDestination()
    {
        Directory.CreateDirectory(FilePath);
        var original = Path.Combine(FilePath, "keep");
        File.WriteAllText(original, "original");
        var error = Record.Exception(() => FileStore().Save(new TestProfile()));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.Equal("original", File.ReadAllText(original));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(FilePath)!));
    }

    [Theory]
    [InlineData(null, "zh-Hans-TW", "zh-Hans")]
    [InlineData("system", "zh-Hant-CN", "zh-Hant")]
    [InlineData(null, "zh-hk", "zh-Hant")]
    [InlineData(null, "yue", "zh-Hant")]
    [InlineData(null, "zh-MY", "zh-Hans")]
    [InlineData(null, "zh-Latn", "en")]
    [InlineData(null, "ja-JP", "ja")]
    [InlineData("en", "ja-JP", "en")]
    [InlineData("zh-Hant", "en-GB", "zh-Hant")]
    public void LanguageMatchesExistingSavedAndSystemCultureRules(string? saved, string systemCulture, string expected)
    {
        Assert.Equal(expected, SettingsLanguage.Resolve(saved, systemCulture));
    }

    public void Dispose() => root.Delete(true);
}
