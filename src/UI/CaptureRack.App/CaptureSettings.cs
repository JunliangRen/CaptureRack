using System.Text.Json;
using System.Text.Json.Serialization;
using CaptureRack.Core.Settings;
using CaptureRack.DeckLink;
using CaptureRack.DeviceControl;
using CaptureRack.Recording;

namespace CaptureRack.App;

internal sealed record CaptureSettings : DesktopPreferences
{
    public string CaptureBackendId { get; init; } = DeckLinkBackend.BackendId;
    public DeckLinkSettings DeckLink { get; init; } = new();
    public DirectShowSettings DirectShow { get; init; } = new();
    public FireWireSettings FireWire { get; init; } = new();
    public RfSettings Rf { get; init; } = new();
    public string TestSignalScenario { get; init; } = "Normal";
    public ControlDeviceAddress? ControlDevice { get; init; }
    public string OutputFolder { get; init; } = "";
    public string RecordingLabel { get; init; } = "";
    public RecordingEncoding RecordingEncoding { get; init; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecordingEncoding? CustomEncoding { get; init; }
    [JsonIgnore]
    public RecordingEncoding EditorEncoding => !RecordingEncoding.IsSoftware &&
        RecordingEncodingRules.IsSoftwarePreference(CustomEncoding) ? CustomEncoding! : RecordingEncoding;

    [JsonPropertyOrder(1)]
    public string AudioOutputDeviceId { get; init; } = "";
    [JsonPropertyOrder(1)]
    public string AudioOutputDeviceName { get; init; } = "";
}

internal static class CaptureSettingsStore
{
    internal static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptureRack", "settings.json");

    private static readonly SettingsFile<CaptureSettings> Store = new(FilePath, ReadProfile, WriteProfile);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static CaptureSettings Load() => Store.Load();
    public static (CaptureSettings Profile, Exception? Error) LoadForStartup() => Store.LoadForStartup();
    public static void Save(CaptureSettings settings) => Store.Save(settings);
    internal static CaptureSettings Read(Stream stream) => Store.Read(stream);
    internal static string Serialize(CaptureSettings settings) => Store.Serialize(settings);

    // Preserve the on-disk Windows profile, including the original indented line endings.
    private static string WriteProfile(CaptureSettings settings) =>
        JsonSerializer.Serialize(settings, JsonOptions).Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n";

    private static CaptureSettings ReadProfile(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(nameof(CaptureSettings.DeckLink), out var deckLink) ||
            deckLink.ValueKind != JsonValueKind.Object)
            throw new JsonException("Missing or invalid DeckLink settings.");

        var settings = root.Deserialize<CaptureSettings>() ?? throw new JsonException("Empty settings.");
        return settings.RecordingEncoding is { } encoding && Enum.IsDefined(encoding.Output)
            ? settings : settings with { RecordingEncoding = new() };
    }
}
