using System.Text.Json;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraPreviewDiagnosticTests
{
    private sealed record Format(string Encoding);
    private sealed record CaptureFailure(string Stage, string Message);

    // Local copy of the DirectShow v1 payload predating the shared report.
    private sealed record DirectShowV1(string State, Format? NegotiatedVideo, Format? NegotiatedAudio,
        long ReceivedFrames, long DecodedFrames, long UnreadableFrames, CaptureFailure? Failure);

    [Theory]
    [InlineData("active", true, true, 12L, 7L, 3L)]
    [InlineData("cancelled", true, false, 5000000000L, 4000000000L, 2L)]
    [InlineData("end_of_stream", true, true, 2L, 0L, 2L)]
    [InlineData("error", false, false, 0L, 0L, 0L)]
    public void DirectShowV1SerializesIdentically(string state, bool hasVideo, bool hasAudio,
        long received, long decoded, long unreadable)
    {
        var video = hasVideo ? new Format("NV12") : null;
        var audio = hasAudio ? new Format("PCM") : null;
        var failure = state == "error" ? new CaptureFailure("Open device", "Unavailable") : null;
        var previous = new DirectShowV1(state, video, audio, received, decoded, unreadable, failure);
        var current = new CameraPreviewDiagnostic<Format, Format, CaptureFailure>(
            state, video, audio, received, decoded, unreadable, failure);
        Assert.Equal(JsonSerializer.Serialize(previous), JsonSerializer.Serialize(current));
    }
}
