namespace CaptureRack.Monitoring.Session;

public readonly record struct StudioFooterPresentation(string? TitleKey, string? HintKey)
{
    public bool WarnRecordingLoss => TitleKey != null;

    public static StudioFooterPresentation Signal(bool recording, bool noInput) =>
        recording && noInput ? new("NoInputSignal", "RecordingNoInput") : default;

    public static bool ShowResult(bool qcActive, bool hasResult, bool changingRecording) =>
        hasResult && !qcActive && !changingRecording;
}
