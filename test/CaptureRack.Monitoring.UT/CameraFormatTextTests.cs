using System.Globalization;
using CaptureRack.Core;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraFormatTextTests
{
    private static readonly CameraFormatText Text = new(key => key switch
    {
        "CameraPacketCount" => "{0}: {1:N0}",
        "DsDriverDrops" => "Driver: {0}",
        "CameraPcmFrames" => "{0:N0} frames",
        "CameraFirstPacket" => "{0}: {1} ({2}–{3} ms)",
        "DsAudioDescription" => "{0} {1} Hz {2} ch {3} bit",
        "DsVideo" => "Video",
        "DsAudio" => "PCM",
        _ => key
    });

    [Theory]
    [InlineData(null, null, null, null, null, null)]
    [InlineData(null, null, null, "no video", null, "no video")]
    [InlineData(null, null, 0, null, null, "PCM · 0 B")]
    [InlineData(null, null, 16, "no video", "lost input", "no video\nPCM · 16 B\nPCM · lost input")]
    [InlineData(100, true, null, "no video", null, "100 B · scan")]
    [InlineData(0, false, null, null, null, "0 B · scan · CameraInvalidVideoSample")]
    [InlineData(1, null, 16, null, "lost input", "1 B · scan · CameraUnknownVideoSample\nPCM · 16 B\nPCM · lost input")]
    public void PreviewRowsReflectOnlyDeliveredStreamsAndReportedFailures(int? video, bool? complete, int? audio,
        string? videoFailure, string? audioFailure, string? expected) =>
        Assert.Equal(expected, Text.DescribeSamples(video, "scan", complete, audio, videoFailure, audioFailure));

    [Fact]
    public void InspectionDistinguishesUnknownDriverStatisticsFromZeroOutputDrops()
    {
        Assert.Equal("Video: 0\nDriver: CameraNotReported",
            Text.DescribeInspection(0, null, null, null, "scan", null, null, null));
        Assert.Equal("Video: 0\nPCM: 0\nDriver: 0\nCameraSequenceGaps · CameraNotReported\nCameraVideoOutputDrops · 0",
            Text.DescribeInspection(0, 0, 0, null, "scan", null, null, null, new(1, 0, null, 0, 0), 0));
    }

    [Theory]
    [InlineData("en-US", "1,234", "12.3456", "29.97")]
    [InlineData("de-DE", "1.234", "12,3456", "29,97")]
    public void InspectionAndFormatRowsFollowTheDisplayCulture(string culture, string bytes, string ms, string fps)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var video = new CapturePacketInfo(1234, TimeSpan.FromTicks(123456), null, false);
            var pcm = new CapturePacketInfo(48, null, TimeSpan.Zero, true);
            Assert.Equal($"Video: 4\nPCM: 3\nDriver: 2\nCameraSequenceGaps · 1\nCameraVideoOutputDrops · 5\n" +
                $"Video: {bytes} B · scan ({ms}–— ms)\nPCM: 48 B · 12 frames (—–0 ms)",
                Text.DescribeInspection(4, 3, 2, video, "scan", true, pcm, 12, new(4, 3, 1, 0, 0), 5));
            Assert.Equal($"NV12 · 720 × 480 · {fps} fps · scan", Text.DescribeVideo("NV12", 720, 480, 29.97003, "scan"));
            Assert.Equal("MPEG-2", Text.DescribeVideo("MPEG-2", null, null, null, "scan"));
            Assert.Equal("PCM 48000 Hz 2 ch 16 bit", Text.DescribeAudio("PCM", 48000, 2, 16));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
