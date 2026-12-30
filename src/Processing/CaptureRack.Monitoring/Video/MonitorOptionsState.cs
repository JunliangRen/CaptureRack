namespace CaptureRack.Monitoring.Video;

/// <summary>Display preferences with the scan lock and listening state of one monitor.</summary>
public readonly record struct MonitorOptionsState(
    string Deinterlace, bool DeinterlaceLocked, string Aspect, string Matrix,
    bool SafeArea, bool Ntsc480Guide, bool Listening, double Volume)
{
    public string EffectiveDeinterlace => DeinterlaceLocked ? "Off" : Deinterlace;

    public bool HasOverrides => SafeArea || Ntsc480Guide ||
        !string.Equals(Aspect, "Auto", StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(Matrix, "Auto", StringComparison.OrdinalIgnoreCase) ||
        (!DeinterlaceLocked && !string.Equals(Deinterlace, "BobWeave", StringComparison.OrdinalIgnoreCase));

    public double Gain => Math.Clamp(Volume, 0, 1);
    public int VolumePercent => (int)Math.Round(Gain * 100);
}
