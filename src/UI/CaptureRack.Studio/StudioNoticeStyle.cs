using CaptureRack.App;

namespace CaptureRack.Studio;

internal static class StudioNoticeStyle
{
    internal static (string Soft, string Solid, string Glyph) For(TelemetrySeverity severity) => severity switch
    {
        TelemetrySeverity.Normal => ("StudioSignalLockSoftBrush", "StudioSignalLockBrush", "\uE73E"),
        TelemetrySeverity.Info => ("StudioInfoSoftBrush", "StudioInfoBrush", "\uE946"),
        TelemetrySeverity.Caution => ("StudioCautionSoftBrush", "StudioCautionBrush", "\uE7BA"),
        _ => ("StudioDangerSoftBrush", "StudioDangerBrush", "\uE783")
    };

    internal static TelemetrySeverity CameraCatalogSeverity(string noticeKey, bool hasFormat) => noticeKey switch
    {
        "CameraInspectionFailed" => hasFormat ? TelemetrySeverity.Caution : TelemetrySeverity.Danger,
        "AvCameraDenied" or "AvCameraRestricted" => TelemetrySeverity.Caution,
        _ => TelemetrySeverity.Info
    };
}
