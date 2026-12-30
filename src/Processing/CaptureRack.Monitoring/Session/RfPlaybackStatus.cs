using CaptureRack.App;
using CaptureRack.Monitoring.Rf;
using CaptureRack.SignalCapture;

namespace CaptureRack.Monitoring.Session;

public readonly record struct RfPlaybackStatus(string TitleKey, string? Detail, TelemetrySeverity Severity)
{
    public static RfPlaybackStatus From(RfPlaybackFile? file, RfFileMonitorSnapshot? snapshot, string? openingPath, string? commandError) =>
        From(file, snapshot, openingPath, commandError, null);

    public static RfPlaybackStatus From(RfPlaybackFile? file, RfFileMonitorSnapshot? snapshot, string? openingPath,
        string? commandError, string? decoderError) =>
        FromPosition(file, snapshot?.Position, snapshot?.IsPlaying == true, openingPath, commandError ?? snapshot?.Error ?? decoderError);

    public static RfPlaybackStatus From(RfPlaybackFile? file, RfFileMonitorSnapshot? snapshot, string? openingPath,
        string? commandError, string? decoderError, string? filterError, bool noLockedField)
    {
        var status = From(file, snapshot, openingPath, commandError, decoderError ?? filterError);
        return noLockedField && status.TitleKey == "StudioRfPaused"
            ? status with { TitleKey = "StudioRfNoLockedField" }
            : status;
    }

    // A paused decoded field can own the playhead after its reader has been released.
    public static RfPlaybackStatus FromPosition(RfPlaybackFile? file, long? position, bool playing,
        string? openingPath = null, string? error = null)
    {
        if (openingPath != null)
            return new("StudioRfOpeningFile", openingPath, TelemetrySeverity.Info);
        if (error != null)
            return new("PreviewFailed", error, TelemetrySeverity.Danger);
        if (file == null || position == null)
            return new("StudioNoRfFile", null, TelemetrySeverity.Info);
        if (playing)
            return new("StudioRfPlaying", file.Path, TelemetrySeverity.Normal);
        return new(file.IsAtEnd(position.Value) ? "StudioRfFileEnd" : "StudioRfPaused", file.Path, TelemetrySeverity.Info);
    }
}
