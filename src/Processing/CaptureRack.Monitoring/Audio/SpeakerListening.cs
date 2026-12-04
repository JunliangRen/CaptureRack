namespace CaptureRack.Audio;

/// <summary>Listening choices for a desktop window. Only the ordinary capture choice is persisted.</summary>
public sealed class SpeakerListening
{
    public bool CaptureEnabled { get; set; }
    public bool RfEnabled { get; private set; } = true;
    public bool EnabledFor(bool rfAudio) => rfAudio ? RfEnabled : CaptureEnabled;

    public void Toggle(bool rfAudio)
    {
        if (rfAudio) RfEnabled = !RfEnabled;
        else CaptureEnabled = !CaptureEnabled;
    }

    public static bool ShowActiveIcon(bool enabled, double volume) => enabled && volume > 0.005;
}
