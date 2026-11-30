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
    [JsonPropertyOrder(1)]
    public string AudioOutputDeviceId { get; init; } = "";
    [JsonPropertyOrder(1)]
    public string AudioOutputDeviceName { get; init; } = "";
}

internal sealed record DirectShowSettings
{
    public string? DeviceId { get; init; }
    public string? PinId { get; init; }
    public bool? IsInfrared { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? FramesPerSecond { get; init; }
    public string? Encoding { get; init; }
    public int? VideoFormatIndex { get; init; }
    public int? AudioFormatIndex { get; init; }
}

internal sealed record FireWireSettings
{
    public string? DeviceId { get; init; }
}

internal sealed record RfSettings
{
    public string? DeviceKey { get; init; }
    public int FormatIndex { get; init; }
    public int DddRateMsps { get; init; } = 40;
    public string? Sw401 { get; init; }
    public bool TestRamp { get; init; }
    public int RtlModeIndex { get; init; }
    public uint RtlFrequencyHz { get; init; } = 1_500_000;
    public bool RtlCustomFrequency { get; init; }
    public int RtlSampleRateHz { get; init; } = 1_024_000;
    public bool RtlCustomRate { get; init; }
    public int RtlVgaIndex { get; init; } = 8;
    public int PreviewTypeIndex { get; init; }
    public bool PalPreview { get; init; }
    public int? VhsStandardIndex { get; init; }
    public int VhsProfileIndex { get; init; }
    public int BetaProfileIndex { get; init; }
    public int PreviewDecodeThreads { get; init; } = Math.Min(4, Environment.ProcessorCount);
    public int Ac3DelayMs { get; init; } = 128;
    public bool BetaMonitorAudio { get; init; } = true;
    public int LdTrackIndex { get; init; }
    public int FieldViewIndex { get; init; }
    public bool FullRaster { get; init; }
    public bool CvbsRestore { get; init; }
}

internal sealed record DeckLinkSettings
{
    public long? DeviceId { get; init; }
    public string? DeviceName { get; init; }
    public uint? VideoSource { get; init; }
    public uint? AudioSource { get; init; }
    public bool ModeSelected { get; init; }
    public uint? ModeId { get; init; }
    public uint? VideoFormat { get; init; }
    public uint? AudioFormat { get; init; }
    public uint AudioChannels { get; init; } = CaptureAudio.Channels;
    public string AnalogNtscIre { get; init; } = "Driver";
    public string AnalogComponentLevel { get; init; } = "Driver";
    public string AnalogAudioLevel { get; init; } = "Driver";
    public bool AnalogAudioGainOverride { get; init; }
    public double AnalogAudioGainLeftDb { get; init; }
    public double AnalogAudioGainRightDb { get; init; }
    public bool AnalogAudioGainLinked { get; init; } = true;
    public VancInputOptions VancInput { get; init; } = new();
}

internal static class CaptureSettingsStore
{
    internal static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptureRack", "settings.json");

    private static readonly SettingsFile<CaptureSettings> Store = new(FilePath, ReadProfile, WriteProfile);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static CaptureSettings Load() => Store.Load();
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
