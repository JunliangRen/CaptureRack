using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Session;

/// <summary>One slider gesture belongs to one open file, even when the same path is opened again.</summary>
public sealed class RfPlaybackSeek
{
    private RfPlaybackFile? file;
    private long? target;

    public bool PointerDown { get; private set; }
    public bool Pending => target.HasValue;
    public bool CanFollowReader => !PointerDown && !Pending;

    public bool Bind(RfPlaybackFile? source)
    {
        if (ReferenceEquals(file, source)) return false;
        Cancel();
        file = source;
        return true;
    }

    public void BeginDrag() => PointerDown = true;

    public long? Move(double seconds, bool enabled, bool updatingPosition)
    {
        if (!enabled || updatingPosition || file == null) return null;
        return target = file.SampleAt(seconds);
    }

    // A timer can commit during a drag. Releasing afterwards must not seek a second time.
    public long? Commit()
    {
        var sample = target;
        target = null;
        return sample;
    }

    public long? EndDrag()
    {
        if (!PointerDown) return null;
        PointerDown = false;
        return Commit();
    }

    public void Cancel()
    {
        PointerDown = false;
        target = null;
    }
}
