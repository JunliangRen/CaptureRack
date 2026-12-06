using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace CaptureRack.Monitoring.Session;

// Drivers supply their own format and error payloads. Keep the DirectShow v1 envelope stable.
public class CameraDiagnosticReport
{
    [return: NotNullIfNotNull(nameof(message))]
    public static string? RedactDevice(string? message, string deviceId, StringComparison comparison) =>
        string.IsNullOrEmpty(deviceId) ? message : message?.Replace(deviceId, "[device]", comparison);

    public int ReportVersion { get; } = 1;
    public required string Backend { get; init; }
    public DateTimeOffset CapturedAt { get; init; } = DateTimeOffset.Now;
    public string? ApplicationVersion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WindowsVersion { get; init; }
    public required object Device { get; init; }
    public object? DeviceQueryFailure { get; init; }
    public required CameraFormatDiscovery FormatDiscovery { get; init; }
    public object? InputRoute { get; init; }
    public required CameraSelectedFormats SelectedFormats { get; init; }
    public object? CameraControls { get; init; }
    public object? CameraControlFailure { get; init; }
    public object? Negotiation { get; init; }
    public object? Sample { get; init; }
    public object? Preview { get; init; }
}

public sealed record CameraFormatDiscovery(int? AdvertisedFormatCount, object? Failure);
public sealed record CameraSelectedFormats(object? Video, object? Audio);
