namespace CaptureRack.Monitoring.Session;

public readonly record struct CameraFormatAvailability(bool Selected, bool CanPreview, bool CanRecord, bool CanInspect)
{
    public string? PreviewHintKey => this switch
    {
        { Selected: false } or { CanPreview: true } => null,
        { CanRecord: true } => "CameraRecordOnly",
        { CanInspect: true } => "DsPreviewUnsupported",
        _ => "CameraPreviewUnavailable"
    };
}
