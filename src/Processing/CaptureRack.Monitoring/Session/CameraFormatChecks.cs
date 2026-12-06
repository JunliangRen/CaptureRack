namespace CaptureRack.Monitoring.Session;

/// <summary>Format checks for the current camera input selection, in completion order.</summary>
public sealed class CameraFormatChecks<T> where T : class
{
    public T? Negotiation { get; private set; }
    public T? Sample { get; private set; }
    public T? Latest { get; private set; }

    public void SetResult(bool sample, T? result)
    {
        Latest = result;
        if (sample) Sample = result;
        else Negotiation = result;
    }

    public void Clear()
    {
        Latest = Negotiation = Sample = null;
    }
}
