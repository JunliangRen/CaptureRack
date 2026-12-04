namespace CaptureRack.Monitoring.Session;

public readonly record struct PreviewPlaceholderState(
    bool Visible, bool WaitingForFrame, bool ShowAction, string TitleKey, string? HintKey, string ActionKey)
{
    public static PreviewPlaceholderState Resolve(WorkspaceInputKind input, bool hasPicture, bool active,
        bool hasVideo, bool canStart, bool needsFile = false, string? mediaHint = null)
    {
        bool rf = input is WorkspaceInputKind.RfFile or WorkspaceInputKind.RfReceiver;
        bool openFile = input == WorkspaceInputKind.RfFile && needsFile;
        bool visible = !hasPicture || openFile || (rf && !hasVideo);
        (string title, string? hint, string action) = input switch
        {
            WorkspaceInputKind.RfFile when openFile => ("RfOpenFile", "RfPlaybackDropHint", "RfOpenFile"),
            WorkspaceInputKind.RfFile or WorkspaceInputKind.RfReceiver =>
                (hasVideo ? "WaitingPreview" : "RfNoVideoModeTitle", hasVideo ? "RfReadyHint" : "RfNoVideoModeHint",
                    input == WorkspaceInputKind.RfFile ? "RfPlay" : "StartPreview"),
            WorkspaceInputKind.Media => (mediaHint ?? "WaitingPreview", null, hasVideo ? "StartPreview" : "DsStartInput"),
            _ => ("WaitingPreview", "PreviewBeforeRecording", "StartPreview")
        };
        return new(visible, visible && active && hasVideo && !openFile,
            visible && !active && canStart && input != WorkspaceInputKind.Unavailable, title, hint, action);
    }
}
