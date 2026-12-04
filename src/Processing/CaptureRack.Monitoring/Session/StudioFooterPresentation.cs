namespace CaptureRack.Monitoring.Session;

public readonly record struct StudioFooterPresentation(string? TitleKey, string? HintKey)
{
    public bool WarnRecordingLoss => TitleKey != null;

    public static StudioFooterPresentation Signal(bool recording, bool noInput) =>
        recording && noInput ? new("NoInputSignal", "RecordingNoInput") : default;

    public static bool ShowResult(bool qcActive, bool hasResult, bool changingRecording) =>
        ShowResult(qcActive, hasResult, recording: false, changingRecording);

    public static bool ShowResult(bool qcActive, bool hasResult, bool recording, bool changingRecording) =>
        hasResult && !qcActive && !recording && !changingRecording;
}
