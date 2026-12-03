namespace CaptureRack.Monitoring.Session;

public readonly record struct RfPlaybackControls(bool Playing, bool Ended, bool Opening,
    bool Inspecting, bool HasHeldField, bool CanStep, bool CanPauseAndStep)
{
    public string ActionLabel => Playing ? "RfPause" : Ended ? "RfReplay" : "RfPlay";
    public bool StepEnabled => !Opening && !Inspecting && (CanStep || CanPauseAndStep);
    public bool ShowHold => !Playing && HasHeldField && !Opening && !Inspecting && CanStep;
}
