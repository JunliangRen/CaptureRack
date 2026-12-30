namespace CaptureRack.Monitoring.Session;

public enum WorkspaceInputKind { Unavailable, Capture, Media, RfReceiver, RfFile }
public enum WorkspaceQcState { Idle, Running, Cancelling }
public enum PreviewStopState { Unavailable, Available, Stopping }

// Values observed by the host at a single UI update. ForegroundQc excludes queued RF verification.
public readonly record struct WorkspaceCommandState
{
    public WorkspaceInputKind Input { get; init; }
    public bool SettingsReady { get; init; }
    public bool Closing { get; init; }
    public bool FinishingForClose { get; init; }
    public bool Loading { get; init; }
    public bool PickingOutput { get; init; }
    public bool Scanning { get; init; }
    public bool RestartingPreview { get; init; }
    public bool RecordingTransition { get; init; }
    public WorkspaceQcState ForegroundQc { get; init; }
    public bool BackgroundQcPending { get; init; }
    public bool PreviewActive { get; init; }
    public bool RecordingActive { get; init; }
    public bool FinalizingRecording { get; init; }
    public PreviewStopState PreviewStop { get; init; }
    public bool SourceReady { get; init; }
    public bool OpeningFileOrInspectingField { get; init; }
    public bool PreviewReady { get; init; }
    public bool SupportsRecording { get; init; }
    public bool SourceCanRecord { get; init; }
    public bool CanRecordAudio { get; init; }
    public bool HasRecorder { get; init; }
    public bool InvalidBitrate { get; init; }
    public bool RequiresDeinterlace { get; init; }
    public bool HasOutputPath { get; init; }
    public bool OutputDirectoryReady { get; init; }

    public static WorkspaceQcState GetForegroundQcState(CancellationTokenSource? check) => check switch
    {
        null => WorkspaceQcState.Idle,
        { IsCancellationRequested: true } => WorkspaceQcState.Cancelling,
        _ => WorkspaceQcState.Running
    };

    public bool CanSwitchSource => CanSwitch(PreviewActive || Scanning || RestartingPreview,
        RecordingActive, RecordingTransition, ForegroundQc != WorkspaceQcState.Idle);

    public static bool CanSwitch(bool inputBusy, bool recording, bool changingRecording, bool foregroundQc) =>
        CanSwitch(inputBusy || recording || changingRecording, foregroundQc);

    public static bool CanSwitch(bool inputBusy, bool foregroundQc) => !inputBusy && !foregroundQc;

    public WorkspaceCommands Evaluate()
    {
        bool rf = Input is WorkspaceInputKind.RfReceiver or WorkspaceInputKind.RfFile;
        bool file = Input == WorkspaceInputKind.RfFile;
        bool live = Input is WorkspaceInputKind.Capture or WorkspaceInputKind.Media;
        bool checkingFile = ForegroundQc != WorkspaceQcState.Idle;
        bool changing = RecordingActive || RecordingTransition;
        bool ready = SettingsReady && !Closing && !Loading && !PickingOutput;
        bool idle = ready && CanSwitchSource;
        bool canStart = idle && SourceReady && (rf || live);
        bool canStop = PreviewActive && PreviewStop == PreviewStopState.Available;
        bool preview = rf
            ? !FinishingForClose && !Closing && !changing && (canStop || (canStart && !OpeningFileOrInspectingField))
            : PreviewActive ? !Closing && !changing && canStop : canStart;
        bool record = Input switch
        {
            WorkspaceInputKind.RfReceiver => !FinishingForClose && (RecordingActive ? !FinalizingRecording :
                !Closing && !checkingFile && SourceReady && OutputDirectoryReady && (idle || (PreviewReady && canStop))),
            WorkspaceInputKind.Media => !checkingFile && !Closing && !FinishingForClose && (RecordingActive
                ? !FinalizingRecording : !PickingOutput && !InvalidBitrate && !RequiresDeinterlace && SourceCanRecord && HasOutputPath),
            WorkspaceInputKind.Capture => !checkingFile && !Closing && PreviewActive && !RecordingTransition &&
                (RecordingActive || (PreviewReady && !InvalidBitrate && !RequiresDeinterlace && SourceCanRecord && CanRecordAudio &&
                    HasRecorder && !PickingOutput && canStop && HasOutputPath)),
            _ => false
        };

        string? previewReason = null;
        if (!preview && !Closing && !FinishingForClose && PreviewStop != PreviewStopState.Stopping)
        {
            if (RecordingActive) previewReason = "TooltipStopRecordingFirst";
            else if (checkingFile) previewReason = "TooltipWaitForQc";
            else if (rf && !SourceReady) previewReason = file ? "RfPlaybackDropHint" : "RfReadyHint";
            else if (!PreviewActive && live) previewReason = "SelectInputs";
        }

        string? recordReason = null;
        if (!record && !file && (live || rf) && !Closing && !FinishingForClose && !RecordingTransition && !FinalizingRecording)
        {
            if (checkingFile) recordReason = "TooltipWaitForQc";
            else if (InvalidBitrate) recordReason = "EncodingBadBitrate";
            else if (live && RequiresDeinterlace) recordReason = "EncodingInterlacedWarning";
            else if (rf && !OutputDirectoryReady) recordReason = "ChooseOutput";
            else if (!rf && !HasOutputPath) recordReason = "ExistingOutput";
            else if (rf) recordReason = !SourceReady ? "RfReadyHint" : PreviewActive ? "WaitingPreview" : null;
            else if (!PreviewActive) recordReason = "PreviewBeforeRecording";
            else if (Input == WorkspaceInputKind.Media) recordReason = SupportsRecording ? "WaitingFirstFrame" : "DsRecordUnsupported";
            else if (!SourceCanRecord) recordReason = "AutoRecordingHint";
            else if (!CanRecordAudio) recordReason = "TooltipAudioFormatMismatch";
        }

        return new(idle, file, new(preview, previewReason), new(record, recordReason),
            !file && (Input != WorkspaceInputKind.Media || SupportsRecording),
            !file && ready && !changing && !RestartingPreview,
            ShowQcActivity: checkingFile || BackgroundQcPending,
            CanCheckFile: ready && !changing && !checkingFile && (idle || Input == WorkspaceInputKind.Media),
            ForegroundQc: ForegroundQc);
    }
}

public readonly record struct WorkspaceCommand(bool Enabled, string? DisabledReasonKey);

public readonly record struct WorkspaceCommands(bool Idle, bool FilePlayback, WorkspaceCommand PreviewOrPlayback,
    WorkspaceCommand Recording, bool ShowRecording, bool CanChooseOutput, bool ShowQcActivity, bool CanCheckFile,
    WorkspaceQcState ForegroundQc)
{
    public bool ShowCancelQc => ForegroundQc != WorkspaceQcState.Idle;
    public bool CanCancelQc => ForegroundQc == WorkspaceQcState.Running;
}

// The timeline and the fullscreen window use the same resolved state as the capture footer.
// A host may further restrict a command while its device or output editor is busy.
public readonly record struct WorkspaceTransport(bool ShowPreview, bool ShowRecording,
    bool PreviewEnabled, bool RecordEnabled, string? PreviewHint, string? RecordHint)
{
    // Buttons and accelerators dispatch synchronously. Report both immediate and delayed
    // failures on the calling UI context without holding a lock for the session lifetime.
    public static Action BindAsync(Func<Task> execute, Action<Exception> reportFailure)
    {
        return () => _ = RunAsync();

        async Task RunAsync()
        {
            try { await execute(); }
            catch (Exception ex) { reportFailure(ex); }
        }
    }

    public bool TryInvoke(StudioShortcut command, Action? preview, Action? record)
    {
        var action = command switch
        {
            StudioShortcut.Preview when ShowPreview && PreviewEnabled => preview,
            StudioShortcut.Record when ShowRecording && RecordEnabled => record,
            _ => null
        };
        if (action == null) return false;
        action();
        return true;
    }

    public static WorkspaceTransport From(WorkspaceCommands commands, Func<string, string> label,
        bool allowPreview = true, bool allowRecording = true)
    {
        bool preview = commands.PreviewOrPlayback.Enabled && allowPreview;
        bool record = commands.Recording.Enabled && allowRecording;
        return new(!commands.FilePlayback, commands.ShowRecording, preview, record,
            !preview && commands.PreviewOrPlayback.DisabledReasonKey is { } reason ? label(reason) : null,
            !record && commands.Recording.DisabledReasonKey is { } recordReason ? label(recordReason) : null);
    }
}
