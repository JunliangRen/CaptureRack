using CaptureRack.DeckLink;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private Task? VancScanTask => deckLinkInspector.ActiveVancScan;

    private bool scanBeforePreviewRestart;

    private Task ScanVancAsync()
    {
        if (CanReopenDeckLinkPreview && VancScanTask == null)
        {
            scanBeforePreviewRestart = true;
            RequestDeckLinkPreviewRestart();
            return Task.CompletedTask;
        }
        if (VancScanTask == null && (!IsDeckLinkActive || closing || loading || pickingOutput || captureTask != null ||
            qcStop != null || recordingSession || recordingTransition || restartPreviewRequested))
            return Task.CompletedTask;
        return deckLinkInspector.RunVancScanAsync(DeckLinkCapture.ScanVanc, () => closing, UpdateControls);
    }
}
