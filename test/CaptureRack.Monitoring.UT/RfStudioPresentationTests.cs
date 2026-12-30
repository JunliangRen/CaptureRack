using CaptureRack.App;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfStudioPresentationTests
{
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, null)]
    [InlineData(3, null)]
    public void FieldStepsRestoreTheOriginalFrameOrStackedViewOnce(int mode, int? restore)
    {
        var hold = new RfFieldHold();
        Assert.Equal(3, hold.Step(mode, 3));
        Assert.Equal(2, hold.Step(3, 2));
        Assert.Equal(restore.HasValue, hold.IsTemporary);
        Assert.Equal(restore ?? 2, hold.PreferredMode(2));
        Assert.Equal(restore, hold.Release());
        Assert.False(hold.IsTemporary);
        Assert.Null(hold.Release());
        Assert.Equal(2, hold.Step(1, 2));
        Assert.Equal(1, hold.Release());
    }

    [Theory]
    [InlineData(false, false, false, false, false, false, false)]
    [InlineData(false, false, false, true, false, true, false)]
    [InlineData(false, true, true, false, false, false, false)]
    [InlineData(true, false, true, false, true, false, false)]
    [InlineData(true, true, false, false, true, true, false)]
    [InlineData(true, true, true, false, true, true, true)]
    public void FullscreenTransportMatchesTheNativeSource(bool fileMode, bool loaded, bool video, bool recording,
        bool playback, bool clock, bool step) =>
        Assert.Equal(new FullscreenTransport(playback, clock, step), FullscreenTransport.ForSource(fileMode, loaded, video, recording));

    [Theory]
    [InlineData(false, false, 0, null, null, null, "StudioNoRfFile", null, TelemetrySeverity.Info)]
    [InlineData(false, false, 0, null, "missing", null, "PreviewFailed", "missing", TelemetrySeverity.Danger)]
    [InlineData(true, true, 25, "new.s16", null, "read error", "StudioRfOpeningFile", "new.s16", TelemetrySeverity.Info)]
    [InlineData(true, true, 25, null, "open error", "read error", "PreviewFailed", "open error", TelemetrySeverity.Danger)]
    [InlineData(true, false, 100, null, null, "read error", "PreviewFailed", "read error", TelemetrySeverity.Danger)]
    [InlineData(true, true, 25, null, null, null, "StudioRfPlaying", "live.s16", TelemetrySeverity.Normal)]
    [InlineData(true, false, 25, null, null, null, "StudioRfPaused", "live.s16", TelemetrySeverity.Info)]
    [InlineData(true, false, 100, null, null, null, "StudioRfFileEnd", "live.s16", TelemetrySeverity.Info)]
    public void PlaybackStatusFollowsTheCurrentFileOperation(bool loaded, bool playing, long position, string? opening,
        string? commandError, string? readerError, string title, string? detail, TelemetrySeverity severity)
    {
        RfPlaybackFile? file = loaded ? new("live.s16", 100, 40_000_000, false) : null;
        RfFileMonitorSnapshot? snapshot = loaded ? new(position, playing, 0, null, readerError) : null;
        var expected = new RfPlaybackStatus(title, detail, severity);
        Assert.Equal(expected, RfPlaybackStatus.From(file, snapshot, opening, commandError));
        Assert.Equal(expected, RfPlaybackStatus.FromPosition(file, position, playing, opening, commandError ?? readerError));
    }

    [Theory]
    [InlineData(true, null, null, "decode")]
    [InlineData(false, null, null, "decode")]
    [InlineData(false, null, "read", "read")]
    [InlineData(true, "open", "read", "open")]
    public void DecoderFailureSurvivesStopAndDoesNotHideAnInputFailure(bool playing, string? command, string? read, string detail)
    {
        var file = new RfPlaybackFile("held.s16", 100, 40_000_000, false);
        var snapshot = new RfFileMonitorSnapshot(playing ? 50 : 100, playing, 0, null, read);
        Assert.Equal(new RfPlaybackStatus("PreviewFailed", detail, TelemetrySeverity.Danger),
            RfPlaybackStatus.From(file, snapshot, null, command, "decode"));
        Assert.Equal(RfPlaybackStatus.From(file, snapshot, null, command),
            RfPlaybackStatus.From(file, snapshot, null, command, null));
    }

    [Theory]
    [InlineData(null, null, null, "filter")]
    [InlineData(null, null, "decoder", "decoder")]
    [InlineData(null, "read", "decoder", "read")]
    [InlineData("command", "read", "decoder", "command")]
    public void FilePreviewErrorsTakePrecedenceOverMissingFields(string? command, string? read, string? decode, string detail)
    {
        var file = new RfPlaybackFile("clip.s16", 100, 20_000_000, false);
        var snapshot = new RfFileMonitorSnapshot(25, false, 0, null, read);
        Assert.Equal(new RfPlaybackStatus("PreviewFailed", detail, TelemetrySeverity.Danger),
            RfPlaybackStatus.From(file, snapshot, null, command, decode, "filter", true));
        Assert.Equal(new RfPlaybackStatus("StudioRfOpeningFile", "next.s16", TelemetrySeverity.Info),
            RfPlaybackStatus.From(file, snapshot, "next.s16", command, decode, "filter", true));
    }

    [Theory]
    [InlineData(false, false, 0, "StudioNoRfFile")]
    [InlineData(true, false, 25, "StudioRfNoLockedField")]
    [InlineData(true, false, 100, "StudioRfFileEnd")]
    [InlineData(true, true, 25, "StudioRfPlaying")]
    public void MissingFieldOnlyReplacesPausedStatus(bool loaded, bool playing, long position, string title)
    {
        RfPlaybackFile? file = loaded ? new("clip.s16", 100, 20_000_000, false) : null;
        RfFileMonitorSnapshot? snapshot = loaded ? new(position, playing, 0, null, null) : null;
        var original = RfPlaybackStatus.From(file, snapshot, null, null);
        Assert.Equal(original with { TitleKey = title }, RfPlaybackStatus.From(file, snapshot, null, null, null, null, true));
        Assert.Equal(original, RfPlaybackStatus.From(file, snapshot, null, null, null, null, false));
    }

    [Theory]
    [InlineData(0, false, "StudioRfPaused")]
    [InlineData(99, false, "StudioRfPaused")]
    [InlineData(100, false, "StudioRfFileEnd")]
    [InlineData(100, true, "StudioRfPlaying")]
    [InlineData(0, true, "StudioRfPlaying")]
    public void HeldFieldUsesTheDisplayedSampleEvenWithoutAnOpenReader(long position, bool playing, string key)
    {
        var file = new RfPlaybackFile("held.s16", 100, 40_000_000, false);
        var status = RfPlaybackStatus.FromPosition(file, position, playing);
        Assert.Equal(key, status.TitleKey);
        Assert.Equal(file.Path, status.Detail);
        Assert.Equal(playing ? TelemetrySeverity.Normal : TelemetrySeverity.Info, status.Severity);
    }

    [Theory]
    [InlineData(false, false, false, false, false, false, false, "RfPlay", false, false)]
    [InlineData(true, false, false, false, false, false, true, "RfPause", true, false)]
    [InlineData(true, true, false, false, false, false, true, "RfPause", true, false)]
    [InlineData(false, true, false, true, true, true, false, "RfReplay", false, false)]
    [InlineData(false, true, false, false, false, true, false, "RfReplay", true, false)]
    [InlineData(false, false, false, false, true, true, false, "RfPlay", true, true)]
    [InlineData(false, false, true, false, true, true, false, "RfPlay", false, false)]
    [InlineData(false, false, false, true, true, true, false, "RfPlay", false, false)]
    [InlineData(true, false, false, false, true, true, true, "RfPause", true, false)]
    public void TransportKeepsHeldAndLiveCommandsDistinct(bool playing, bool ended, bool opening,
        bool inspecting, bool held, bool step, bool pauseStep, string label, bool enabled, bool showHold)
    {
        var controls = new RfPlaybackControls(playing, ended, opening, inspecting, held, step, pauseStep);
        Assert.Equal((label, enabled, showHold), (controls.ActionLabel, controls.StepEnabled, controls.ShowHold));
    }

    [Theory]
    [InlineData(false, false, false, false, false, false)]
    [InlineData(true, false, false, false, true, true)]
    [InlineData(true, true, false, false, false, false)]
    [InlineData(true, false, true, false, false, false)]
    [InlineData(true, false, false, true, false, true)]
    [InlineData(true, true, false, true, false, false)]
    [InlineData(true, false, true, true, false, false)]
    public void OnlyAnOutstandingSeekAdmitsAnotherTargetWhileBusy(bool fileMode, bool busy, bool inspecting,
        bool seeking, bool open, bool seek)
    {
        var availability = new RfPlaybackAvailability(fileMode, busy, inspecting, seeking);
        Assert.Equal(open, availability.CanOpen);
        Assert.False(availability.CanSeek(null));
        Assert.Equal(seek, availability.CanSeek(new RfPlaybackFile("file.s16", 100, 40_000_000, false)));
        var controls = availability.Transport(null, null, false, false, false, false);
        Assert.Equal("RfPlay", controls.ActionLabel);
        Assert.False(controls.StepEnabled);
        Assert.False(controls.ShowHold);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedTransportPreservesDesktopFileActions(bool uno)
    {
        var file = new RfPlaybackFile("held.s16", 100, 40_000_000, false);
        for (int flags = 0; flags < (uno ? 256 : 128); flags++)
        {
            bool playing = (flags & 1) != 0, video = (flags & 2) != 0;
            bool opening = (flags & 4) != 0, inspecting = (flags & 8) != 0;
            bool hasPicture = (flags & 16) != 0, temporary = (flags & 32) != 0;
            bool end = (flags & 64) != 0, seeking = uno && (flags & 128) != 0;
            var available = new RfPlaybackAvailability(true, opening, inspecting, seeking);
            var transport = available.Transport(file, end ? file.Samples : 50, playing,
                video, hasPicture && (!uno || video), temporary);

            // Compare the effective actions with each host's original toolbar and shortcut predicates.
            bool step = uno
                ? !opening && !inspecting && !seeking && video && (playing || hasPicture)
                : !opening && !inspecting && (playing ? video : hasPicture);
            Assert.Equal(playing ? "RfPause" : end ? "RfReplay" : "RfPlay", transport.ActionLabel);
            Assert.Equal(step, transport.StepEnabled);
            Assert.Equal(temporary && !playing && step, transport.ShowHold);
            Assert.Equal(inspecting, transport.Inspecting);
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0L, false)]
    [InlineData(99L, false)]
    [InlineData(100L, true)]
    public void ReplayBeginsAtTheExclusiveEndOfTheFile(long? position, bool atEnd)
    {
        var file = new RfPlaybackFile("live.s16", 100, 40_000_000, false);
        Assert.Equal(atEnd, file.IsAtEnd(position));
    }

    [Theory]
    [InlineData(RfSourceKind.None, false, false, false, false)]
    [InlineData(RfSourceKind.File, false, true, false, false)]
    [InlineData(RfSourceKind.File, true, true, true, false)]
    [InlineData(RfSourceKind.Domesday, false, false, false, true)]
    [InlineData(RfSourceKind.Rtl, true, false, false, true)]
    public void InspectorFollowsSourceEvenWhenPreviousFileIsRetained(RfSourceKind kind,
        bool loaded, bool picker, bool rate, bool tuning)
    {
        var view = new RfInspectorPresentation(kind, loaded);
        Assert.Equal((picker, rate, tuning), (view.FilePicker, view.FileRate, view.CaptureTuning));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LayoutAndSavedInstrumentFollowNegotiatedTracks(bool picture, bool audio)
    {
        var capabilities = CaptureRack.App.WorkspaceCapabilities.Rf.WithDecodedTracks(picture, audio);
        var presentation = new WorkspacePresentation(capabilities, true, false);
        foreach (var mode in Enum.GetValues<WorkspaceLayoutMode>())
        {
            foreach (var requested in new[] { SplitSecondaryInstrument.Vector, SplitSecondaryInstrument.Spectrum })
            {
                var layout = presentation.Arrange(mode, requested);
                bool split = mode is WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Events;
                Assert.Equal(picture && (split || mode == WorkspaceLayoutMode.Scopes), layout.ShowsLuma);
                Assert.Equal(picture && split, layout.ShowsInstrumentSwitcher);
                if (layout.ShowsInstruments)
                    Assert.Equal(!picture || mode == WorkspaceLayoutMode.Spectrum ? SplitSecondaryInstrument.Spectrum :
                        split ? requested : SplitSecondaryInstrument.Vector, layout.PanelInstrument);
                Assert.Equal(audio, presentation.ShowsAudioMeter(1000, audio));
            }
        }
    }
}
