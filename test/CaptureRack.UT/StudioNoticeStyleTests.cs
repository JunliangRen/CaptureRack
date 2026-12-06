using CaptureRack.App;
using CaptureRack.Studio;
using Xunit;

namespace CaptureRack.UT;

public sealed class StudioNoticeStyleTests
{
    [Theory]
    [InlineData(TelemetrySeverity.Normal, "SignalLock", "\uE73E")]
    [InlineData(TelemetrySeverity.Info, "Info", "\uE946")]
    [InlineData(TelemetrySeverity.Caution, "Caution", "\uE7BA")]
    [InlineData(TelemetrySeverity.Danger, "Danger", "\uE783")]
    public void CameraTapeAndQcUseTheNativeBrushesAndGlyph(TelemetrySeverity severity, string color, string glyph)
    {
        Assert.Equal(($"Studio{color}SoftBrush", $"Studio{color}Brush", glyph), StudioNoticeStyle.For(severity));
    }

    [Fact]
    public void PartialDiscoveryStillOffersTheUsableCamera() =>
        Assert.Equal(TelemetrySeverity.Caution, StudioNoticeStyle.CameraCatalogSeverity("CameraInspectionFailed", hasFormat: true));

    [Theory]
    [InlineData("CameraInspectionFailed", TelemetrySeverity.Danger)]
    [InlineData("AvCameraDenied", TelemetrySeverity.Caution)]
    [InlineData("AvCameraRestricted", TelemetrySeverity.Caution)]
    [InlineData("AvCameraRequestAccess", TelemetrySeverity.Info)]
    [InlineData("AvCameraNoDevices", TelemetrySeverity.Info)]
    [InlineData("V4l2NoDevices", TelemetrySeverity.Info)]
    public void CameraNoticeDistinguishesMissingDevicePermissionAndDriverFailure(string key, TelemetrySeverity severity) =>
        Assert.Equal(severity, StudioNoticeStyle.CameraCatalogSeverity(key, hasFormat: false));
}
