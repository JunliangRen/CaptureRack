using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class ClipFilenameCheckTests
{
    [Theory]
    [InlineData("YYYYMMDD_HHmmss", ".flac", ".flac")]
    [InlineData("YYYYMMDD_HHmmss_fff", ".cu8", ".cu8")]
    [InlineData("YYYYMMDD_HHmmss_fff", ".mov (.mov / .mp4 / .mkv)", ".mp4")]
    [InlineData("YYYYMMDD_HHmmss", ".mov (.mov / .mp4 / .mkv)", ".mkv")]
    public void MatchesOnlyTheRecordingTimestampAndPublishedExtension(string pattern, string options, string actual)
    {
        const string prefix = "Tape (.mov) CaptureRack_YYYYMMDD_HHmmss_fff_CaptureRack_";
        ClipFilenameCheck.Verify(prefix + pattern + "_video" + options,
            Path.Combine("folder", prefix + "20240229_235959_009_video" + actual));
    }

    [Theory]
    [InlineData("20230229_010203_004", "side", "IQ", "flac")]
    [InlineData("20240229_010203", "side", "IQ", "flac")]
    [InlineData("20240229_010203_004", "other", "IQ", "flac")]
    [InlineData("20240229_010203_004", "side", "ADC", "flac")]
    [InlineData("20240229_010203_004", "side", "IQ", "cu8")]
    public void RejectsWrongClockReelFormatOrExtension(string time, string reel, string tag, string extension)
    {
        Assert.Throws<InvalidDataException>(() => ClipFilenameCheck.Verify("side_CaptureRack_YYYYMMDD_HHmmss_IQ.flac",
            $"{reel}_CaptureRack_{time}_{tag}.{extension}"));
    }

    [Fact]
    public void RejectsContainerOutsideTheDisplayedFallbacks() =>
        Assert.Throws<InvalidDataException>(() => ClipFilenameCheck.Verify("CaptureRack_YYYYMMDD_HHmmss_video.mov (.mov / .mkv)",
            "CaptureRack_20240901_101112_345_video.mp4"));
}
