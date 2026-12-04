namespace CaptureRack.Monitoring.Video;

/// <summary>Tracks whether the current picture can use the preferred deinterlacer.</summary>
public sealed class PreviewScanState
{
    public bool DeinterlaceLocked { get; private set; }
    public event Action? Changed;

    public void Observe(bool? interlaced)
    {
        bool locked = interlaced == false;
        if (DeinterlaceLocked == locked) return;
        DeinterlaceLocked = locked;
        Changed?.Invoke();
    }
}
