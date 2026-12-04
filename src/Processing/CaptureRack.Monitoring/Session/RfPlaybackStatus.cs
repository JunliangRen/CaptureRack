using CaptureRack.App;
using CaptureRack.Monitoring.Rf;
using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Session;

public readonly record struct RfPlaybackStatus(string TitleKey, string? Detail, TelemetrySeverity Severity)
{
    public static RfPlaybackStatus From(RfPlaybackFile? file, RfFileMonitorSnapshot? snapshot, string? openingPath, string? commandError)
    {
        if (openingPath != null)
            return new("StudioRfOpeningFile", openingPath, TelemetrySeverity.Info);
        if ((commandError ?? snapshot?.Error) is { } error)
            return new("PreviewFailed", error, TelemetrySeverity.Danger);
        if (file == null || snapshot == null)
            return new("StudioNoRfFile", null, TelemetrySeverity.Info);
        if (snapshot.IsPlaying)
            return new("StudioRfPlaying", file.Path, TelemetrySeverity.Normal);
        return new(snapshot.Position == file.Samples ? "StudioRfFileEnd" : "StudioRfPaused", file.Path, TelemetrySeverity.Info);
    }
}
