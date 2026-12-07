namespace CaptureRack.Monitoring.Session;

/// <summary>The spectrum source follows the active RF track across workspace layouts.</summary>
public sealed class RfSpectrumSelection
{
    private bool rfActive;
    public bool CanChoosePcm { get; private set; }
    public bool PcmSelected { get; private set; }
    public bool ShowRfPlot => rfActive && !PcmSelected;

    public void Configure(bool active, bool hasAudio)
    {
        rfActive = active;
        CanChoosePcm = active && hasAudio;
        if (!CanChoosePcm) PcmSelected = false;
    }

    public bool Select(bool pcm)
    {
        if (!CanChoosePcm || PcmSelected == pcm) return false;
        PcmSelected = pcm;
        return true;
    }
}
