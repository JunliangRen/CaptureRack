namespace CaptureRack.Monitoring.Session;

public static class RecordingTransitionText
{
    public static string? Resolve(bool transitioning, string? statusKey, string? sourceDetail, Func<string, string> localize)
    {
        if (!transitioning) return null;
        if (!string.IsNullOrWhiteSpace(sourceDetail)) return sourceDetail;
        return localize(statusKey is "StartingRecording" or "StopRecording" or "FinalizingMov" or "DsRecordFinalizing"
            ? statusKey : "QcFinishing");
    }
}
