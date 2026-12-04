using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using Xunit;
using static CaptureRack.Monitoring.Session.WorkspaceInputKind;

namespace CaptureRack.Monitoring.UT;

public sealed class PreviewPlaceholderTests
{
    [Theory]
    [InlineData(RfFile, false, true, "RfOpenFile", "RfPlaybackDropHint", "RfOpenFile")]
    [InlineData(RfFile, false, false, "RfNoVideoModeTitle", "RfNoVideoModeHint", "RfPlay")]
    [InlineData(RfFile, true, false, "WaitingPreview", "RfReadyHint", "RfPlay")]
    [InlineData(RfReceiver, true, false, "WaitingPreview", "RfReadyHint", "StartPreview")]
    [InlineData(RfReceiver, false, false, "RfNoVideoModeTitle", "RfNoVideoModeHint", "StartPreview")]
    [InlineData(Media, false, false, "ProviderHint", null, "DsStartInput")]
    [InlineData(Media, true, false, "ProviderHint", null, "StartPreview")]
    [InlineData(Capture, true, false, "WaitingPreview", "PreviewBeforeRecording", "StartPreview")]
    public void IdleSourceOffersItsOwnActionAndHint(WorkspaceInputKind input, bool video, bool needsFile,
        string title, string? hint, string action)
    {
        var state = PreviewPlaceholderState.Resolve(input, false, false, video, true, needsFile, "ProviderHint");
        Assert.Equal(new PreviewPlaceholderState(true, false, true, title, hint, action), state);
        Assert.False(PreviewPlaceholderState.Resolve(input, false, false, video, false, needsFile).ShowAction);
    }

    [Theory]
    [InlineData(Capture)]
    [InlineData(Media)]
    [InlineData(RfReceiver)]
    [InlineData(RfFile)]
    public void FirstFrameClearsWaitAndPausedPictureStaysVisible(WorkspaceInputKind input)
    {
        var waiting = PreviewPlaceholderState.Resolve(input, false, true, true, true);
        Assert.Equal((true, true, false), (waiting.Visible, waiting.WaitingForFrame, waiting.ShowAction));
        foreach (bool active in new[] { true, false })
        {
            var picture = PreviewPlaceholderState.Resolve(input, true, active, true, true);
            Assert.Equal((false, false, false), (picture.Visible, picture.WaitingForFrame, picture.ShowAction));
        }
        var stopped = PreviewPlaceholderState.Resolve(input, false, false, true, true);
        Assert.Equal((true, false, true), (stopped.Visible, stopped.WaitingForFrame, stopped.ShowAction));
    }

    [Theory]
    [InlineData(RfFile)]
    [InlineData(RfReceiver)]
    [InlineData(Media)]
    public void ActiveSourceWithoutVideoNeverWaitsForAFrame(WorkspaceInputKind input)
    {
        var state = PreviewPlaceholderState.Resolve(input, false, true, false, true);
        Assert.Equal((true, false, false), (state.Visible, state.WaitingForFrame, state.ShowAction));
    }

    [Theory]
    [InlineData(false, 0, 0, false, null)]
    [InlineData(false, 0, 3, true, null)]
    [InlineData(true, 0, 0, false, "DsWaitingForFrames")]
    [InlineData(true, 0, 3, false, "DsPreviewUnreadable")]
    [InlineData(true, 1, 3, false, "DsWaitingForFrames")]
    [InlineData(true, 0, 0, true, "DsMpeg2RecordOnly")]
    [InlineData(true, 0, 3, true, "DsMpeg2RecordOnly")]
    public void CameraFirstFrameHintFollowsTheCaptureSession(bool active, long decoded, long unreadable,
        bool recordOnly, string? expected)
    {
        string? hint = CameraTelemetry.PreviewHint(active, decoded, unreadable, recordOnly);
        Assert.Equal(expected, hint);
        var state = PreviewPlaceholderState.Resolve(Media, decoded > 0, active, !recordOnly, true, mediaHint: hint);
        Assert.Equal(expected ?? "WaitingPreview", state.TitleKey);
        Assert.Equal(active && !recordOnly && decoded == 0, state.WaitingForFrame);
        Assert.Equal(decoded == 0, state.Visible);
    }

    [Fact]
    public void EmptyFileAndAudioOnlySelectionsIgnoreAnOldPicture()
    {
        var empty = PreviewPlaceholderState.Resolve(RfFile, true, false, true, true, needsFile: true);
        Assert.True(empty.Visible && empty.ShowAction);
        Assert.Equal("RfOpenFile", empty.ActionKey);
        var audioOnly = PreviewPlaceholderState.Resolve(RfReceiver, true, true, false, true);
        Assert.True(audioOnly.Visible);
        Assert.False(audioOnly.WaitingForFrame);
        Assert.False(PreviewPlaceholderState.Resolve(Unavailable, false, false, true, true).ShowAction);
        Assert.Equal("WaitingPreview", PreviewPlaceholderState.Resolve(Media, false, true, true, false).TitleKey);
    }
}
