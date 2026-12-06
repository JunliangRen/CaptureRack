using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraFormatAvailabilityTests
{
    [Theory]
    [InlineData(false, false, false, false, null)]
    [InlineData(false, false, true, true, null)]
    [InlineData(true, true, false, false, null)]
    [InlineData(true, true, true, true, null)]
    [InlineData(true, false, true, false, "CameraRecordOnly")]
    [InlineData(true, false, true, true, "CameraRecordOnly")]
    [InlineData(true, false, false, true, "DsPreviewUnsupported")]
    [InlineData(true, false, false, false, "CameraPreviewUnavailable")]
    public void HintReflectsAvailableOperations(bool selected, bool preview, bool record, bool inspect, string? hint)
    {
        var format = new CameraFormatAvailability(selected, preview, record, inspect);
        Assert.Equal(hint, format.PreviewHintKey);
    }
}
