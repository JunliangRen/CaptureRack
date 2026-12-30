using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RecordingPathTests
{
    [Theory]
    [InlineData("")]
    [InlineData("relative")]
    public void CameraRecordingRequiresAnAbsoluteFolder(string path)
    {
        Assert.False(RecordingPaths.IsOutputFolder(path));
        Assert.Null(RecordingPaths.PrepareOutputFolder(path));
        Assert.False(RecordingPaths.IsCameraOutputFolder(path));
        Assert.Null(RecordingPaths.PrepareCameraOutputFolder(path));
    }

    [Fact]
    public void CameraFolderIsCreatedOnlyOnRecordAndCanBeReused()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string folder = Path.Combine(root.FullName, "卷 01", "camera");
            Assert.True(RecordingPaths.IsOutputFolder(folder));
            Assert.False(RecordingPaths.IsOutputFolder(folder + '\0'));
            Assert.Null(RecordingPaths.PrepareOutputFolder(folder + '\0'));
            Assert.True(RecordingPaths.IsCameraOutputFolder(folder));
            Assert.False(Directory.Exists(folder));
            Assert.Equal(folder, RecordingPaths.PrepareCameraOutputFolder(folder));
            Assert.True(Directory.Exists(folder));
            string file = Path.Combine(folder, "clip");
            File.WriteAllText(file, "existing");
            Assert.Equal(folder, RecordingPaths.PrepareCameraOutputFolder(folder));
            Assert.ThrowsAny<IOException>(() => RecordingPaths.PrepareCameraOutputFolder(file));
            Assert.ThrowsAny<IOException>(() => RecordingPaths.PrepareCameraOutputFolder(Path.Combine(file, "child")));
            Assert.Equal("existing", File.ReadAllText(file));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("a:b", "a_b")]
    [InlineData(" Tape/04\\Side?A. ", "Tape_04_Side_A")]
    [InlineData(" ._ ", "")]
    public void UsesPortableVolumeLabels(string label, string expected) =>
        Assert.Equal(expected, RecordingPaths.SanitizeLabel(label));

    [Theory]
    [InlineData(null, "TestSignal")]
    [InlineData("._?", "TestSignal")]
    [InlineData("  卷/01  ", "TestSignal_卷_01")]
    public void BothTestSignalHostsUseTheNativeReelPrefix(string? input, string expected) =>
        Assert.Equal(expected, RecordingPaths.TestSignalLabel(input));

    [Theory]
    [InlineData(RecordingOutput.Native, null, 2, "10bit-Uncompressed_16bit-PCM")]
    [InlineData(RecordingOutput.Native, null, 8, "10bit-Uncompressed_16bit-8ch-PCM")]
    [InlineData(RecordingOutput.Ffv1, RecordingAudioCodec.Flac8, 8, "Encoded_FFV1_FLAC8")]
    [InlineData(RecordingOutput.Ffv1, RecordingAudioCodec.Pcm, 8, "Encoded_FFV1_PCM")]
    [InlineData(RecordingOutput.H264, RecordingAudioCodec.Aac320, 0, "Encoded_H264")]
    [InlineData(RecordingOutput.Mpeg2, RecordingAudioCodec.Mp2384, 2, "Encoded_MPEG2_MP2_384")]
    public void VideoNameDisplaysTheTagThatIsRecorded(RecordingOutput output, RecordingAudioCodec? audio, int channels, string tag)
    {
        var profile = new RecordingEncoding(output, AudioCodec: audio);
        var date = new DateTime(2026, 12, 1, 12, 34, 56, 789);
        var audioTag = channels == 8 ? "16bit-8ch-PCM" : "16bit-PCM";
        string Name(DateTime? time) => RecordingPaths.VideoClipName("A/B", time, profile, channels, "10bit-Uncompressed", audioTag);
        var extensions = output switch
        {
            RecordingOutput.Native => ".mov",
            RecordingOutput.Mpeg2 => ".mp4 (.mp4 / .mkv)",
            _ => ".mov (.mov / .mp4 / .mkv)"
        };
        Assert.Equal($"A_B_CaptureRack_YYYYMMDD_HHmmss_{tag}{extensions}", Name(null));
        Assert.Equal($"A_B_CaptureRack_20261201_123456_789_{tag}" + (profile.IsSoftware ? ".mkv" : ".mov"), Name(date));
    }

    [Theory]
    [InlineData("V4L2", "YUY2", false, ".mov (.mov / .mp4 / .mkv)")]
    [InlineData("AVFoundation", "v210", true, ".mov (.mov / .mp4 / .mkv)")]
    [InlineData("AVFoundation", "MJPG", false, ".ts (.ts / .mov / .mp4 / .mkv)")]
    [InlineData("V4L2", "MPEG2", false, ".mp4 (.mp4 / .mkv)")]
    [InlineData("AVFoundation", "MPEG2", true, ".mov (.mov / .mp4 / .mkv)")]
    [InlineData("V4L2", "MJPG", true, ".mov (.mov / .mp4 / .mkv)")]
    public void CameraPreviewUsesTheNegotiatedFormatAndWriterContainerOrder(string backend, string tag, bool software, string extensions)
    {
        var date = new DateTime(2026, 12, 1, 12, 34, 56, 789);
        Assert.Equal($"A_B_CaptureRack_YYYYMMDD_HHmmss_fff_{backend}_{tag}{extensions}",
            RecordingPaths.CameraClipName("A/B", null, backend, tag, software));
        Assert.Equal($"A_B_CaptureRack_20261201_123456_789_{backend}_{tag}.mkv",
            RecordingPaths.CameraClipName("A/B", date, backend, tag, software));
    }

    [Theory]
    [InlineData("16bit-PCM")]
    [InlineData("16bit-8ch-PCM")]
    public void TestSignalMovUsesNativeFormatAndCollisionSequence(string audioTag)
    {
        var folder = Path.Combine(Path.GetTempPath(), "signal");
        var prefix = Path.Combine(folder, "TestSignal_CaptureRack_20261125_093045_123");
        var formats = $"_10bit-Uncompressed_{audioTag}.mov";
        var time = new DateTime(2026, 11, 25, 9, 30, 45, 123);
        var occupied = new HashSet<string> { prefix + formats, prefix + "_2" + formats };
        Assert.Equal(prefix + "_3" + formats,
            RecordingPaths.BuildMovPath(folder, "TestSignal", time, "10bit-Uncompressed", audioTag, occupied.Contains));
    }
}
