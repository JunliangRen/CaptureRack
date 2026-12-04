using System.Text.Json.Serialization;

namespace CaptureRack.Camera;

public sealed record CameraInput(
    [property: JsonPropertyName("index")] uint Index,
    [property: JsonPropertyName("name")] string Name);
