namespace CaptureRack.Monitoring.Session;

// Query at invocation time: an async seek can change availability between two key repeats.
public sealed class RfPlaybackCommands(Func<bool> canToggle, Func<bool> canStepBack, Func<bool> canStepForward)
{
    public event Action? ToggleRequested;
    public event Action<bool>? StepRequested;

    public bool TryInvoke(StudioShortcut command)
    {
        switch (command)
        {
            case StudioShortcut.Preview or StudioShortcut.PlayPause when canToggle() && ToggleRequested is { } toggle:
                toggle();
                return true;
            case StudioShortcut.PreviousField when canStepBack() && StepRequested is { } previous:
                previous(false);
                return true;
            case StudioShortcut.NextField when canStepForward() && StepRequested is { } next:
                next(true);
                return true;
            default:
                return false;
        }
    }
}
