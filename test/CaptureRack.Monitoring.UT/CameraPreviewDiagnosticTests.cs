using System.Text.Json;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraPreviewDiagnosticTests
{
    private sealed record Format(string Encoding);
    private sealed record CaptureFailure(string Stage, string Message);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EachInspectionRetainsTheOtherResultAndSelectionChangesClearBoth(bool sample)
    {
        var checks = new CameraFormatChecks<Format>();
        var previous = new Format("NV12");
        var current = new Format("YUY2");
        checks.SetResult(!sample, previous);
        checks.SetResult(sample, previous);
        checks.SetResult(sample, null);
        Assert.Null(checks.Latest);
        Assert.Null(sample ? checks.Sample : checks.Negotiation);
        Assert.Same(previous, sample ? checks.Negotiation : checks.Sample);
        checks.SetResult(sample, current);
        Assert.Same(current, checks.Latest);
        Assert.Same(current, sample ? checks.Sample : checks.Negotiation);
        Assert.Same(previous, sample ? checks.Negotiation : checks.Sample);
        checks.Clear();
        Assert.Null(checks.Negotiation);
        Assert.Null(checks.Sample);
        Assert.Null(checks.Latest);
        checks.SetResult(!sample, current);
        Assert.Null(sample ? checks.Sample : checks.Negotiation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StoppedPreviewRemainsSelectedUntilAnExplicitInspectionOrInputChange(bool sample)
    {
        var checks = new CameraFormatChecks<Format>();
        var manual = new Format("manual");
        checks.SetResult(sample, manual);
        Assert.Equal(CameraEvidenceView.Manual, checks.View);
        checks.BeginPreview();
        Assert.Equal(CameraEvidenceView.LivePreview, checks.View);
        checks.EndPreview();
        checks.EndPreview();
        Assert.Equal(CameraEvidenceView.StoppedPreview, checks.View);
        Assert.Same(manual, checks.Latest);

        checks.BeginManualCheck();
        Assert.Equal(CameraEvidenceView.Manual, checks.View);
        checks.EndPreview();
        Assert.Equal(CameraEvidenceView.Manual, checks.View);
        Assert.Same(manual, sample ? checks.Sample : checks.Negotiation);

        checks.BeginPreview();
        checks.EndPreview();
        checks.BeginPreview();
        Assert.Equal(CameraEvidenceView.LivePreview, checks.View);
        checks.Clear();
        checks.EndPreview();
        Assert.Equal(CameraEvidenceView.Manual, checks.View);
        Assert.Null(checks.Latest);
    }

    [Fact]
    public void PublishedCameraEvidenceStillResolvesThroughTheOriginalAssemblyName()
    {
        var original = Type.GetType("CaptureRack.Camera.CameraPcmSampleEvidence, CaptureRack.Camera", throwOnError: true);
        Assert.Same(typeof(CaptureRack.Camera.CameraPcmSampleEvidence), original);
        Assert.Equal("CaptureRack.Core", original!.Assembly.GetName().Name);
    }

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
