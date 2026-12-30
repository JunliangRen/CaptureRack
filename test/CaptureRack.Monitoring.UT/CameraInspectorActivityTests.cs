using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraInspectorActivityTests
{
    [Theory]
    [InlineData(false, false, false, false, true, true)]
    [InlineData(false, true, false, false, false, true)]
    [InlineData(true, false, false, false, false, false)]
    [InlineData(true, true, false, false, false, false)]
    [InlineData(false, true, true, false, false, false)]
    [InlineData(false, true, false, true, false, false)]
    [InlineData(false, false, true, false, false, false)]
    [InlineData(false, false, false, true, false, false)]
    public void SourceEditsAndDiagnosticReadsFollowSessionActivity(bool querying, bool capturing, bool recording,
        bool stopping, bool edit, bool copy)
    {
        var activity = new CameraInspectorActivity(querying, capturing, recording, stopping);
        Assert.Equal(activity, new CameraInspectorActivity(querying, capturing, recording, stopping, finalizing: false));
        Assert.Equal(edit, activity.CanChangeSource);
        Assert.Equal(copy, activity.CanReadDiagnostics);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FinalizationKeepsTheInspectorLockedAfterWriterDetach(bool attached, bool capturing)
    {
        var activity = new CameraInspectorActivity(false, capturing, attached, false, finalizing: true);
        Assert.True(activity.Recording);
        Assert.False(activity.CanChangeSource);
        Assert.False(activity.CanReadDiagnostics);
        Assert.Equal(default, CameraRecordingFeedback.For(true, true, false, activity.Recording, "old.json"));
    }
}
