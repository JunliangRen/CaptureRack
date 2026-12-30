using System.Text;
using System.Text.Json;

namespace CaptureRack.QualityControl;

public sealed record NativeCaptureFormat(string Pin, string Encoding, Guid Subtype, int? Width, int? Height,
    long? FrameInterval100ns, string? FieldOrder, int? SampleRate, int? Channels, int? BitsPerSample)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CaptureRack.Camera.CameraInput? InputConnector { get; init; }
}

public sealed record NativeCaptureCounts(long ReceivedPackets, long WrittenPackets, long WrittenBytes,
    long MissingStartTimes, long RepeatedStartTimes, long RegressingStartTimes, long Discontinuities);

public enum NativeContainerStatus
{
    Trying, Verifying, PathExists, MuxFailed, SourceUnverifiable, CandidateUnverifiable, SignatureMismatch,
    IoFailed, ToolsUnavailable, Selected
}

public sealed record NativeContainerAttempt(string Container, NativeContainerStatus Status, string? Detail = null);

public sealed record NativeCaptureReport(
    string FileName, long FileBytes, string? Device, DateTimeOffset StartedUtc, DateTimeOffset StoppedUtc,
    NativeCaptureFormat Video, NativeCaptureFormat? Audio, NativeCaptureCounts VideoCounts, NativeCaptureCounts? AudioCounts,
    long? ExpectedVideoFrames, long PcmSampleFrames, IReadOnlyList<NativeContainerAttempt> ContainerAttempts, string? Error)
{
    // Optional for older clips. The machine doing QC need not be the one that recorded the file.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [System.Text.Json.Serialization.JsonConverter(typeof(BackendConverter))]
    public string? CaptureBackend { get; init; }

    // Bad optional provenance must not discard the negotiated formats and expected counts.
    private sealed class BackendConverter : System.Text.Json.Serialization.JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
                return KnownBackend(reader.GetString());
            reader.Skip();
            return null;
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    internal static string? KnownBackend(string? source) => source is "DirectShow" or "V4L2" or "AVFoundation" ? source : null;

    public long? WriterRejectedPackets { get; init; }
    public long? DriverDroppedVideoFrames { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CaptureRack.Core.VideoSequenceStats? InputVideoSequence { get; init; }

    public static string PathFor(string mediaPath) => mediaPath + ".recording.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public async Task SaveAsync(string mediaPath)
    {
        var report = PathFor(mediaPath);
        var pending = $"{report}.{Guid.NewGuid():N}.partial";
        try
        {
            var json = JsonSerializer.Serialize(this, Options).Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n";
            await File.WriteAllTextAsync(pending, json, new UTF8Encoding(false)).ConfigureAwait(false);
            File.Move(pending, report);
        }
        finally
        {
            if (File.Exists(pending))
                File.Delete(pending);
        }
    }

    internal static async Task<NativeCaptureReport?> ReadAsync(string mediaPath, CancellationToken cancellation)
    {
        var path = PathFor(mediaPath);
        if (!File.Exists(path))
            return null;
        await using var stream = File.OpenRead(path);
        var report = await JsonSerializer.DeserializeAsync<NativeCaptureReport>(stream, Options, cancellation)
            .ConfigureAwait(false);
        if (report is null || !string.Equals(report.FileName, Path.GetFileName(mediaPath),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            report.Video is null || report.VideoCounts is null || report.ContainerAttempts is null || report.FileBytes <= 0)
            throw new InvalidDataException("The recording report does not match the selected media file.");
        return report;
    }
}
