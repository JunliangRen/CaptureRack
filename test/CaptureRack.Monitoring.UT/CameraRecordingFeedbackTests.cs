using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraRecordingFeedbackTests
{
    [Theory]
    [InlineData(false, false, false, false, null, "previous.json")]
    [InlineData(true, false, false, false, "DsRecordUnsupported", "previous.json")]
    [InlineData(true, false, true, false, "DsRecordUnsupported", "previous.json")]
    [InlineData(true, true, false, false, "DsRecordChooseFolder", "previous.json")]
    [InlineData(true, true, true, false, null, "previous.json")]
    [InlineData(true, null, false, false, "DsRecordChooseFolder", "previous.json")]
    [InlineData(true, null, true, false, null, "previous.json")]
    [InlineData(true, false, false, true, null, null)]
    [InlineData(true, true, true, true, null, null)]
    public void RecordingAndSelectionDetermineTheVisibleHintAndReport(bool hasVideo, bool? supported, bool folder,
        bool recording, string? hint, string? report)
    {
        Assert.Equal(new(hint, report), CameraRecordingFeedback.For(hasVideo, supported, folder, recording, "previous.json"));
    }

    [Fact]
    public async Task MissingReportNeverLaunchesAFile()
    {
        bool called = false;
        Assert.False(await default(CameraRecordingFeedback).OpenReportAsync(_ => { called = true; return Task.FromResult(true); }));
        Assert.False(called);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportOpenReturnsTheLauncherResultForThePublishedPath(bool result)
    {
        var feedback = new CameraRecordingFeedback(null, "卷 03/clip.encoding.json");
        string? seen = null;
        Assert.Equal(result, await feedback.OpenReportAsync(path => { seen = path; return Task.FromResult(result); }));
        Assert.Equal(feedback.ReportPath, seen);
    }

    [Fact]
    public async Task LaunchFailureIsReportedToTheView()
    {
        var feedback = new CameraRecordingFeedback(null, "clip.native.json");
        Assert.False(await feedback.OpenReportAsync(_ => Task.FromException<bool>(new IOException("No file handler"))));
    }
}
