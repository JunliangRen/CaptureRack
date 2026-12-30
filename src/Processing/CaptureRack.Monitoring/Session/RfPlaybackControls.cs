using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Session;

// While a seek is draining the previous reader, allow another seek to replace its target.
public readonly record struct RfPlaybackAvailability(bool FileMode, bool Busy, bool Inspecting, bool Seeking = false)
{
    public bool CanOpen => FileMode && !Busy && !Inspecting && !Seeking;
    public bool CanSeek(RfPlaybackFile? file) => FileMode && file != null && !Busy && !Inspecting;

    public RfPlaybackControls Transport(RfPlaybackFile? file, long? position, bool playing,
        bool video, bool heldPicture, bool temporaryHold) =>
        new(playing, FileMode && file?.IsAtEnd(position) == true, !CanOpen, Inspecting,
            FileMode && temporaryHold, FileMode && !playing && heldPicture, FileMode && playing && video);
}

public readonly record struct RfPlaybackControls(bool Playing, bool Ended, bool Opening,
    bool Inspecting, bool HasHeldField, bool CanStep, bool CanPauseAndStep)
{
    public string ActionLabel => Playing ? "RfPause" : Ended ? "RfReplay" : "RfPlay";
    public bool StepEnabled => !Opening && !Inspecting && (CanStep || CanPauseAndStep);
    public bool ShowHold => !Playing && HasHeldField && !Opening && !Inspecting && CanStep;
}
