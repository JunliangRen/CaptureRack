using CaptureRack.DeckLink;
using CaptureRack.Studio;
using Microsoft.UI.Dispatching;

namespace CaptureRack.App.Views;

public sealed partial class DeckLinkInspectorView
{
    private DispatcherQueueTimer? modeTimer;
    private DeckLinkModeDetection? modeDetection;
    private Func<bool>? canDetect;
    private Action<VideoMode?, bool>? presentDetectedMode;
    internal VideoMode? IdleDetectedMode => modeDetection?.Observed;

    internal VideoMode? LastIdlePictureMode => modeDetection?.LastLocked;

    internal void BindModeDetection(Func<CaptureDevice, uint, uint?> read, Func<bool> eligible, Action<VideoMode?, bool> present)
    {
        modeDetection = new(read);
        canDetect = eligible;
        presentDetectedMode = present;
        modeTimer = DispatcherQueue.CreateTimer();
        modeTimer.Interval = TimeSpan.FromSeconds(2);
        modeTimer.Tick += async (_, _) => await PollModeAsync();
    }

    private bool DetectionAvailable() => canDetect?.Invoke() == true && ActiveVancScan == null &&
        SelectedMode is { Id: null } && SelectedDevice != null && SelectedVideoSource != null;

    internal void UpdateModeDetection()
    {
        if (modeDetection == null || modeTimer == null) return;
        if (!DetectionAvailable())
        {
            modeDetection.Select(null);
            modeTimer.Stop();
            return;
        }
        if (modeDetection.Select(new(SelectedDevice!, SelectedVideoSource!, SelectedVideoFormat)))
        {
            modeTimer.Start();
            _ = PollModeAsync();
        }
    }

    private Task PollModeAsync() => modeDetection!.RefreshAsync(DetectionAvailable, presentDetectedMode!);
}
