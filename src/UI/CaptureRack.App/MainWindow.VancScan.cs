namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private Task? VancScanTask => deckLinkInspector.ActiveVancScan;

    private Task ScanVancAsync()
    {
        if (CanReopenDeckLinkPreview && VancScanTask == null)
        {
            RequestDeckLinkPreviewRestart(ScanDeckLinkInputAsync);
            return Task.CompletedTask;
        }
        if (VancScanTask == null && (!IsDeckLinkActive || closing || loading || pickingOutput || captureTask != null ||
            qcStop != null || recordingSession || recordingTransition || previewRestart.Pending))
            return Task.CompletedTask;
        return ScanDeckLinkInputAsync();
    }
}
