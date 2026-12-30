namespace CaptureRack.Monitoring.Session;

public readonly record struct CameraInspectorActivity(bool Querying, bool Capturing, bool Recording, bool Stopping)
{
    // Unix removes the writer from the packet callback before its file is finalized.
    public CameraInspectorActivity(bool querying, bool capturing, bool recording, bool stopping, bool finalizing)
        : this(querying, capturing, recording || finalizing, stopping) { }

    public bool CanReadDiagnostics => !Querying && !Recording && !Stopping;
    public bool CanChangeSource => CanReadDiagnostics && !Capturing;
}
