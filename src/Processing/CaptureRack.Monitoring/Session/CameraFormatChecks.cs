namespace CaptureRack.Monitoring.Session;

public enum CameraEvidenceView { Manual, LivePreview, StoppedPreview }

/// <summary>Format checks for the current camera input selection, in completion order.</summary>
public sealed class CameraFormatChecks<T> where T : class
{
    public CameraEvidenceView View { get; private set; }

    public void BeginPreview() => View = CameraEvidenceView.LivePreview;

    public void EndPreview()
    {
        if (View == CameraEvidenceView.LivePreview) View = CameraEvidenceView.StoppedPreview;
    }

    public void BeginManualCheck() => View = CameraEvidenceView.Manual;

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
        View = CameraEvidenceView.Manual;
        Latest = Negotiation = Sample = null;
    }
}
