namespace CaptureRack.Monitoring.Session;

public readonly record struct CameraInspectorActivity(bool Querying, bool Capturing, bool Recording, bool Stopping)
{
    public bool CanReadDiagnostics => !Querying && !Recording && !Stopping;
    public bool CanChangeSource => CanReadDiagnostics && !Capturing;
}
