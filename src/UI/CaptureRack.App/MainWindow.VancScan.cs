using CaptureRack.DeckLink;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private Task? VancScanTask => deckLinkInspector.ActiveVancScan;

    private Task ScanVancAsync()
    {
        if (VancScanTask == null && (!IsDeckLinkActive || closing || loading || pickingOutput || captureTask != null ||
            qcStop != null || recordingSession || recordingTransition || restartPreviewRequested))
            return Task.CompletedTask;
        return deckLinkInspector.RunVancScanAsync(DeckLinkCapture.ScanVanc, () => closing, UpdateControls);
    }
}
