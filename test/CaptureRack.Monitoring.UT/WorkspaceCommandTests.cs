using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class WorkspaceCommandTests
{
    [Theory]
    [InlineData(false, "FinalizingMov", null, null)]
    [InlineData(false, "RecordingActive", "old clip", null)]
    [InlineData(false, "QcRunning", null, null)]
    [InlineData(true, "StartingRecording", null, "@StartingRecording")]
    [InlineData(true, "FinalizingMov", "", "@FinalizingMov")]
    [InlineData(true, "StopRecording", null, "@StopRecording")]
    [InlineData(true, "DsRecordFinalizing", null, "@DsRecordFinalizing")]
    [InlineData(true, "RecordingActive", " ", "@QcFinishing")]
    [InlineData(true, null, null, "@QcFinishing")]
    [InlineData(true, "StopRecording", "Writer detail", "Writer detail")]
    public void ClipTransitionCaptionFollowsTheWriter(bool changing, string? status, string? detail, string? expected)
    {
        Assert.Equal(expected, RecordingTransitionText.Resolve(changing, status, detail, key => "@" + key));
    }

    private static WorkspaceCommandState Selected(WorkspaceInputKind input) => new()
    {
        Input = input,
        SettingsReady = true,
        SourceReady = true,
        SupportsRecording = true,
        HasOutputPath = true,
        OutputDirectoryReady = true
    };

    [Theory]
    [InlineData(WorkspaceQcState.Idle, false, false, false)]
    [InlineData(WorkspaceQcState.Idle, true, true, false)]
    [InlineData(WorkspaceQcState.Running, true, true, true)]
    [InlineData(WorkspaceQcState.Cancelling, false, true, false)]
    public void UnavailableSourceStillReportsTheIndependentQcState(WorkspaceQcState qc, bool pending, bool busy, bool cancel)
    {
        var state = Selected(WorkspaceInputKind.Unavailable) with { ForegroundQc = qc, BackgroundQcPending = pending };
        var commands = state.Evaluate();
        Assert.False(commands.PreviewOrPlayback.Enabled);
        Assert.False(commands.Recording.Enabled);
        Assert.True(commands.ShowRecording);
        Assert.Equal(busy, commands.ShowQcActivity);
        Assert.Equal(cancel, commands.CanCancelQc);
    }

    private static WorkspaceCommandState Running(WorkspaceInputKind input) => Selected(input) with
    {
        PreviewActive = true,
        PreviewReady = true,
        PreviewStop = PreviewStopState.Available,
        HasRecorder = true,
        CanRecordAudio = true,
        SourceCanRecord = true
    };

    [Theory]
    [InlineData(WorkspaceInputKind.Capture, false, true, "PreviewBeforeRecording")]
    [InlineData(WorkspaceInputKind.Media, false, true, "PreviewBeforeRecording")]
    [InlineData(WorkspaceInputKind.RfReceiver, true, true, null)]
    [InlineData(WorkspaceInputKind.RfFile, false, false, null)]
    [InlineData(WorkspaceInputKind.Unavailable, false, true, null)]
    public void IdleSourcesOfferTheirOriginalActions(WorkspaceInputKind source, bool record, bool showRecord, string? reason)
    {
        var state = Selected(source);
        var actions = state.Evaluate();
        Assert.True(actions.Idle);
        Assert.True(state.CanSwitchSource);
        Assert.False(actions.ShowQcActivity);
        Assert.Equal(new WorkspaceCommand(source != WorkspaceInputKind.Unavailable, null), actions.PreviewOrPlayback);
        Assert.Equal(new WorkspaceCommand(record, reason), actions.Recording);
        Assert.Equal(showRecord, actions.ShowRecording);
        Assert.Equal(source == WorkspaceInputKind.RfFile, actions.FilePlayback);
        Assert.Equal(source != WorkspaceInputKind.RfFile, actions.CanChooseOutput);
    }

    [Fact]
    public void RfFileCommandsAcrossOpenPlayAndPauseNeverOfferRecordingOrOutput()
    {
        var selected = Selected(WorkspaceInputKind.RfFile);
        var empty = selected with { SourceReady = false };
        var opening = selected with { OpeningFileOrInspectingField = true };
        var playing = Running(WorkspaceInputKind.RfFile);
        var stopping = playing with { PreviewStop = PreviewStopState.Stopping };
        foreach (var (state, enabled, reason) in new[]
        {
            (empty, false, (string?)"RfPlaybackDropHint"), (opening, false, null), (selected, true, null),
            (playing, true, null), (stopping, false, null), (selected, true, null)
        })
        {
            var actions = state.Evaluate();
            Assert.True(actions.FilePlayback);
            Assert.Equal(new WorkspaceCommand(enabled, reason), actions.PreviewOrPlayback);
            Assert.Equal(new WorkspaceCommand(false, null), actions.Recording);
            Assert.False(actions.ShowRecording);
            Assert.False(actions.CanChooseOutput);
            Assert.Equal(!state.PreviewActive, state.CanSwitchSource);
        }
    }

    [Fact]
    public void RfReceiverCanStartNextClipWhilePreviousClipIsChecking()
    {
        var monitoring = Running(WorkspaceInputKind.RfReceiver);
        var recording = monitoring with { RecordingActive = true };
        var finishing = recording with { FinalizingRecording = true };
        var backgroundQc = monitoring with { BackgroundQcPending = true };
        var next = backgroundQc with { RecordingActive = true };
        Assert.Equal(new WorkspaceCommand(true, null), monitoring.Evaluate().Recording);
        Assert.Equal(new WorkspaceCommand(false, "TooltipStopRecordingFirst"), recording.Evaluate().PreviewOrPlayback);
        Assert.True(recording.Evaluate().Recording.Enabled);
        Assert.False(recording.Evaluate().CanChooseOutput);
        Assert.Equal(new WorkspaceCommand(false, null), finishing.Evaluate().Recording);
        Assert.Equal(monitoring.Evaluate() with { ShowQcActivity = true }, backgroundQc.Evaluate());
        Assert.Equal(recording.Evaluate() with { ShowQcActivity = true }, next.Evaluate());
        Assert.False(next.CanSwitchSource);
    }

    [Theory]
    [InlineData(WorkspaceInputKind.Capture)]
    [InlineData(WorkspaceInputKind.Media)]
    [InlineData(WorkspaceInputKind.RfReceiver)]
    public void ForegroundCheckBlocksRecordingAndSourceSwitchWhereasBackgroundCheckOnlyShowsActivity(WorkspaceInputKind source)
    {
        var state = Selected(source);
        var foreground = state with { ForegroundQc = WorkspaceQcState.Running };
        Assert.False(foreground.CanSwitchSource);
        Assert.True(foreground.Evaluate().ShowQcActivity);
        Assert.Equal(new WorkspaceCommand(false, "TooltipWaitForQc"), foreground.Evaluate().PreviewOrPlayback);
        Assert.Equal(new WorkspaceCommand(false, "TooltipWaitForQc"), foreground.Evaluate().Recording);
        Assert.True(foreground.Evaluate().CanChooseOutput);
        var background = state with { BackgroundQcPending = true };
        Assert.Equal(state.Evaluate() with { ShowQcActivity = true }, background.Evaluate());
        Assert.True(background.CanSwitchSource);
    }

    [Theory]
    [InlineData(WorkspaceInputKind.Unavailable, false)]
    [InlineData(WorkspaceInputKind.Capture, false)]
    [InlineData(WorkspaceInputKind.Media, true)]
    [InlineData(WorkspaceInputKind.RfReceiver, false)]
    [InlineData(WorkspaceInputKind.RfFile, false)]
    public void ManualFileCheckAndCancellationTrackOnlyTheForegroundJob(WorkspaceInputKind input, bool canCheckDuringPreview)
    {
        var idle = Selected(input);
        var pending = idle with { BackgroundQcPending = true };
        var running = pending with { ForegroundQc = WorkspaceQcState.Running };
        var cancelling = running with { ForegroundQc = WorkspaceQcState.Cancelling };
        foreach (var (state, canPick, busy, showCancel, canCancel) in new[]
        {
            (idle, true, false, false, false),
            (pending, true, true, false, false),
            (running, false, true, true, true),
            (cancelling, false, true, true, false),
            (pending, true, true, false, false)
        })
        {
            var commands = state.Evaluate();
            Assert.Equal((canPick, busy, showCancel, canCancel),
                (commands.CanCheckFile, commands.ShowQcActivity, commands.ShowCancelQc, commands.CanCancelQc));
        }

        var preview = Running(input);
        Assert.Equal(canCheckDuringPreview, preview.Evaluate().CanCheckFile);
        foreach (var state in new[] { preview with { RecordingActive = true }, preview with { RecordingTransition = true },
                     preview with { Closing = true }, preview with { PickingOutput = true },
                     preview with { Loading = true }, preview with { SettingsReady = false } })
            Assert.False(state.Evaluate().CanCheckFile);
    }

    [Fact]
    public void ForegroundQcOwnsAdmissionUntilItsCancellationFinishes()
    {
        using var check = new CancellationTokenSource();
        Assert.Equal(WorkspaceQcState.Idle, WorkspaceCommandState.GetForegroundQcState(null));
        Assert.Equal(WorkspaceQcState.Running, WorkspaceCommandState.GetForegroundQcState(check));
        check.Cancel();
        Assert.Equal(WorkspaceQcState.Cancelling, WorkspaceCommandState.GetForegroundQcState(check));
    }

    [Theory]
    [InlineData(WorkspaceInputKind.Media, true)]
    [InlineData(WorkspaceInputKind.Capture, false)]
    [InlineData(WorkspaceInputKind.RfReceiver, false)]
    [InlineData(WorkspaceInputKind.RfFile, false)]
    public void FileSelectionCompletingAfterTheSessionChangesUsesCurrentAdmission(WorkspaceInputKind source, bool allowPreview)
    {
        var state = Selected(source) with { BackgroundQcPending = true };
        Assert.True(state.Evaluate().CanCheckFile);
        state = state with { PreviewActive = true };
        Assert.Equal(allowPreview, state.Evaluate().CanCheckFile);
        Assert.False((state with { RecordingTransition = true }).Evaluate().CanCheckFile);
        Assert.False((state with { RecordingActive = true }).Evaluate().CanCheckFile);
        Assert.Equal(allowPreview, state.Evaluate().CanCheckFile);
        Assert.True((state with { PreviewActive = false }).Evaluate().CanCheckFile);
    }

    [Fact]
    public void RecordingDisabledReasonsRetainPriorityAndSourceSpecificChecks()
    {
        var capture = Running(WorkspaceInputKind.Capture);
        var media = Running(WorkspaceInputKind.Media);
        var rf = Running(WorkspaceInputKind.RfReceiver);
        foreach (var (state, reason) in new[]
        {
            (capture with { CanRecordAudio = false }, (string?)"TooltipAudioFormatMismatch"),
            (capture with { SourceCanRecord = false, CanRecordAudio = false }, "AutoRecordingHint"),
            (capture with { PreviewReady = false }, null), (capture with { HasRecorder = false }, null),
            (capture with { HasOutputPath = false }, "ExistingOutput"),
            (capture with { InvalidBitrate = true, HasOutputPath = false }, "EncodingBadBitrate"),
            (capture with { ForegroundQc = WorkspaceQcState.Running, InvalidBitrate = true }, "TooltipWaitForQc"),
            (media with { SourceCanRecord = false }, "WaitingFirstFrame"),
            (media with { SourceCanRecord = false, SupportsRecording = false }, "DsRecordUnsupported"),
            (rf with { SourceReady = false }, "RfReadyHint"),
            (rf with { PreviewReady = false }, "WaitingPreview"),
            (rf with { OutputDirectoryReady = false, SourceReady = false }, "ChooseOutput")
        })
            Assert.Equal(new WorkspaceCommand(false, reason), state.Evaluate().Recording);

        Assert.True((media with { OutputDirectoryReady = false }).Evaluate().Recording.Enabled);
        Assert.False((media with { SupportsRecording = false, SourceCanRecord = false }).Evaluate().ShowRecording);
    }

    [Theory]
    [InlineData(WorkspaceInputKind.Capture)]
    [InlineData(WorkspaceInputKind.Media)]
    [InlineData(WorkspaceInputKind.RfReceiver)]
    public void RecordingCanStopEvenIfNewOutputSettingsAreInvalid(WorkspaceInputKind source)
    {
        var recording = Running(source) with
        {
            RecordingActive = true,
            SourceCanRecord = false,
            HasOutputPath = false,
            CanRecordAudio = false,
            InvalidBitrate = true,
            OutputDirectoryReady = false,
            HasRecorder = false
        };
        Assert.True(recording.Evaluate().Recording.Enabled);
        Assert.False(recording.Evaluate().PreviewOrPlayback.Enabled);
        Assert.False(recording.Evaluate().CanChooseOutput);
        var finalizing = source == WorkspaceInputKind.Capture
            ? recording with { RecordingTransition = true } : recording with { FinalizingRecording = true };
        Assert.Equal(new WorkspaceCommand(false, null), finalizing.Evaluate().Recording);
    }

    [Fact]
    public void BeforeFirstFrameAndDuringStopKeepOriginalTransportAvailability()
    {
        var capture = Running(WorkspaceInputKind.Capture);
        var receiver = Running(WorkspaceInputKind.RfReceiver);
        Assert.True((capture with { PreviewReady = false }).Evaluate().PreviewOrPlayback.Enabled);
        Assert.False((receiver with { PreviewReady = false }).Evaluate().Recording.Enabled);
        var stopping = capture with { PreviewStop = PreviewStopState.Stopping };
        Assert.Equal(new WorkspaceCommand(false, null), stopping.Evaluate().PreviewOrPlayback);
        Assert.False(stopping.Evaluate().Recording.Enabled);
        Assert.True(stopping.Evaluate().CanChooseOutput);
        var closing = receiver with { Closing = true };
        Assert.Equal(new WorkspaceCommand(false, null), closing.Evaluate().Recording);
        Assert.Equal(new WorkspaceCommand(false, null), closing.Evaluate().PreviewOrPlayback);
        Assert.False(closing.Evaluate().CanChooseOutput);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AggregatedInputActivityLocksTheSameRackAsIndividualSessionTransitions(bool busy, bool foregroundQc)
    {
        var expected = !busy && !foregroundQc;
        Assert.Equal(expected, WorkspaceCommandState.CanSwitch(busy, foregroundQc));
        Assert.Equal(expected, WorkspaceCommandState.CanSwitch(busy, false, false, foregroundQc));
        Assert.Equal(expected, WorkspaceCommandState.CanSwitch(false, busy, false, foregroundQc));
        Assert.Equal(expected, WorkspaceCommandState.CanSwitch(false, false, busy, foregroundQc));
    }

    [Fact]
    public void OutputPickerAndRackRespectDifferentTransitions()
    {
        var source = Selected(WorkspaceInputKind.Capture);
        foreach (var state in new[] { source with { Loading = true }, source with { PickingOutput = true },
                     source with { SettingsReady = false }, source with { Closing = true } })
        {
            Assert.False(state.Evaluate().Idle);
            Assert.False(state.Evaluate().CanChooseOutput);
            Assert.True(state.CanSwitchSource);
        }
        foreach (var state in new[] { source with { Scanning = true }, source with { RestartingPreview = true },
                     source with { RecordingTransition = true }, source with { RecordingActive = true } })
        {
            Assert.False(state.Evaluate().Idle);
            Assert.False(state.CanSwitchSource);
            Assert.Equal(state.Scanning, state.Evaluate().CanChooseOutput);
        }
    }

    [Theory]
    [InlineData(WorkspaceInputKind.Unavailable)]
    [InlineData(WorkspaceInputKind.Capture)]
    [InlineData(WorkspaceInputKind.Media)]
    [InlineData(WorkspaceInputKind.RfReceiver)]
    [InlineData(WorkspaceInputKind.RfFile)]
    public void TransportMatchesNativeButtonAndTooltipAssignments(WorkspaceInputKind input)
    {
        var idle = Selected(input);
        var live = Running(input);
        static string? LegacyHint(WorkspaceCommand command) =>
            command.DisabledReasonKey is { } key ? "@" + key : null;
        foreach (var state in new[]
                 {
                     idle, idle with { SourceReady = false }, idle with { SupportsRecording = false },
                     idle with { ForegroundQc = WorkspaceQcState.Running }, idle with { OpeningFileOrInspectingField = true },
                     live, live with { PreviewReady = false }, live with { HasOutputPath = false },
                     live with { BackgroundQcPending = true }, live with { OutputDirectoryReady = false },
                     live with { SourceCanRecord = false }, live with { CanRecordAudio = false },
                     live with { RecordingActive = true }, live with { InvalidBitrate = true },
                     live with { RecordingTransition = true }, live with { PreviewStop = PreviewStopState.Stopping },
                     live with { Closing = true }, live with { FinishingForClose = true }
                 })
        {
            var commands = state.Evaluate();
            var expected = new WorkspaceTransport(!commands.FilePlayback, commands.ShowRecording,
                commands.PreviewOrPlayback.Enabled, commands.Recording.Enabled,
                LegacyHint(commands.PreviewOrPlayback), LegacyHint(commands.Recording));
            Assert.Equal(expected, WorkspaceTransport.From(commands, key => "@" + key));
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void ReceiverGuardsCanRestrictButCannotEnableCommands(bool preview, bool record)
    {
        var idle = Selected(WorkspaceInputKind.RfReceiver);
        var allowed = WorkspaceTransport.From(idle.Evaluate(), key => key, preview, record);
        Assert.Equal(new WorkspaceTransport(true, true, preview, record, null, null), allowed);
        var unavailable = idle with { SourceReady = false };
        var blocked = WorkspaceTransport.From(unavailable.Evaluate(), key => key, preview, record);
        Assert.Equal(new WorkspaceTransport(true, true, false, false, "RfReadyHint", "RfReadyHint"), blocked);
    }

    [Fact]
    public void FileSelectionReplacesLocalizedHintAndNeverExposesRecording()
    {
        var idle = Selected(WorkspaceInputKind.RfFile);
        var empty = (idle with { SourceReady = false }).Evaluate();
        foreach (var language in new[] { "en", "zh" })
            Assert.Equal(new WorkspaceTransport(false, false, false, false, language + ":RfPlaybackDropHint", null),
                WorkspaceTransport.From(empty, key => language + ":" + key));
        Assert.Equal(new WorkspaceTransport(false, false, false, false, null, null),
            WorkspaceTransport.From(idle.Evaluate(), key => key, allowPreview: false));
        Assert.Equal(new WorkspaceTransport(false, false, true, false, null, null),
            WorkspaceTransport.From(idle.Evaluate(), key => key));
    }

    [Theory]
    [InlineData(WorkspaceInputKind.Capture)]
    [InlineData(WorkspaceInputKind.Media)]
    public void EncodingHintsBlockStartingOnlyAndRespectQcPriority(WorkspaceInputKind input)
    {
        var ready = Running(input);
        var warning = ready with { RequiresDeinterlace = true };
        var invalid = warning with { InvalidBitrate = true };
        static WorkspaceTransport Resolve(WorkspaceCommandState state) =>
            WorkspaceTransport.From(state.Evaluate(), key => "@" + key);

        Assert.False(Resolve(warning).RecordEnabled);
        Assert.Equal("@EncodingInterlacedWarning", Resolve(warning).RecordHint);
        Assert.Equal("@EncodingBadBitrate", Resolve(invalid).RecordHint);
        Assert.Equal("@TooltipWaitForQc", Resolve(invalid with { ForegroundQc = WorkspaceQcState.Running }).RecordHint);
        Assert.Equal(new WorkspaceTransport(true, true, true, true, null, null), Resolve(ready));
        Assert.Equal(new WorkspaceTransport(true, true, false, true, "@TooltipStopRecordingFirst", null),
            Resolve(invalid with { RecordingActive = true }));
    }

    [Theory]
    [InlineData(StudioShortcut.Preview)]
    [InlineData(StudioShortcut.Record)]
    [InlineData(StudioShortcut.PlayPause)]
    [InlineData(StudioShortcut.PreviousField)]
    [InlineData(StudioShortcut.NextField)]
    [InlineData(StudioShortcut.OpenFile)]
    [InlineData(StudioShortcut.Mute)]
    public void CaptureDispatchRequiresAVisibleEnabledCommandAndExactlyOneMatchingDelivery(StudioShortcut key)
    {
        for (int flags = 0; flags < 16; flags++)
        {
            var transport = new WorkspaceTransport((flags & 1) != 0, (flags & 2) != 0,
                (flags & 4) != 0, (flags & 8) != 0, null, null);
            var calls = new List<StudioShortcut>();
            void Preview() => calls.Add(StudioShortcut.Preview);
            void Record() => calls.Add(StudioShortcut.Record);
            bool expected = key switch
            {
                StudioShortcut.Preview => (flags & 5) == 5,
                StudioShortcut.Record => (flags & 10) == 10,
                _ => false
            };
            Assert.False(transport.TryInvoke(key, null, null));
            Assert.False(transport.TryInvoke(key, key == StudioShortcut.Preview ? null : Preview,
                key == StudioShortcut.Record ? null : Record));
            Assert.Equal(expected, transport.TryInvoke(key, Preview, Record));
            if (expected) Assert.Equal(key, Assert.Single(calls));
            else Assert.Empty(calls);
        }
    }

    [Theory]
    [InlineData(WorkspaceInputKind.Capture)]
    [InlineData(WorkspaceInputKind.Media)]
    [InlineData(WorkspaceInputKind.RfReceiver)]
    public void RepeatedClicksFollowTheLatestRecordingTransition(WorkspaceInputKind input)
    {
        var ready = Running(input);
        var state = ready;
        int calls = 0;
        // The receiver host locks recording during attachment before a writer is visible.
        bool Invoke(StudioShortcut key) => WorkspaceTransport.From(state.Evaluate(), label => label,
                allowRecording: input != WorkspaceInputKind.RfReceiver || !state.RecordingTransition)
            .TryInvoke(key, () => throw new InvalidOperationException(), () =>
            {
                calls++;
                state = state with { RecordingTransition = true, FinalizingRecording = true, SourceCanRecord = false };
            });
        Assert.True(Invoke(StudioShortcut.Record));
        Assert.False(Invoke(StudioShortcut.Record));
        state = ready with { RecordingActive = true };
        Assert.False(Invoke(StudioShortcut.Preview));
        Assert.True(Invoke(StudioShortcut.Record));
        Assert.False(Invoke(StudioShortcut.Record));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransportReportsFailuresOnceAndAllowsTheNextAttempt(bool deferred)
    {
        var expected = new IOException("output");
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0, failures = 0;
        Task Execute()
        {
            if (++calls > 1) return Task.CompletedTask;
            if (deferred) return pending.Task;
            throw expected;
        }
        var toggle = WorkspaceTransport.BindAsync(Execute, error =>
        {
            failures++;
            reported.TrySetResult(error);
        });
        toggle();
        if (deferred)
        {
            Assert.False(reported.Task.IsCompleted);
            pending.SetException(expected);
        }
        Assert.Same(expected, await reported.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        toggle();
        Assert.Equal(2, calls);
        Assert.Equal(1, failures);
    }
}
