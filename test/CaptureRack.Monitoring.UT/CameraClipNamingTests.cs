using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraClipNamingTests
{
    private static readonly DateTime Time = new(2026, 11, 25, 9, 30, 45, 7);
    private const string Prefix = "Tape_01_CaptureRack_20261125_093045_007_";
    private const string Label = " Tape/01 ";

    [Theory]
    [InlineData(RecordingOutput.Ffv1, null, 0, "FFV1")]
    [InlineData(RecordingOutput.Ffv1, null, 2, "FFV1_FLAC8")]
    [InlineData(RecordingOutput.Ffv1, RecordingAudioCodec.Flac8, 8, "FFV1_FLAC8")]
    [InlineData(RecordingOutput.Ffv1, RecordingAudioCodec.Flac8, 16, "FFV1_PCM")]
    [InlineData(RecordingOutput.Ffv1, RecordingAudioCodec.Pcm, 2, "FFV1_PCM")]
    [InlineData(RecordingOutput.H264, RecordingAudioCodec.Aac320, 0, "H264")]
    [InlineData(RecordingOutput.H265, RecordingAudioCodec.Aac320, 2, "H265_AAC320")]
    [InlineData(RecordingOutput.Av1, RecordingAudioCodec.Pcm, 2, "AV1")]
    [InlineData(RecordingOutput.Mpeg2, RecordingAudioCodec.Mp2384, 2, "MPEG2_MP2_384")]
    [InlineData(RecordingOutput.ProRes422Lt, null, 2, "ProRes422LT")]
    [InlineData(RecordingOutput.ProRes422, RecordingAudioCodec.Aac320, 2, "ProRes422_AAC320")]
    public void EncodedDirectShowMatchesTheNativePreviewAndRecording(RecordingOutput output, RecordingAudioCodec? audio,
        int channels, string tag)
    {
        var naming = CameraClipNaming.Encoded("DirectShow", new(output, AudioCodec: audio), channels);
        Assert.Equal(output == RecordingOutput.Mpeg2 ? "MP4 → MKV" : "MOV → MP4 → MKV", naming.ContainerOrder);
        string ext = output == RecordingOutput.Mpeg2 ? ".mp4 (.mp4 / .mkv)" : ".mov (.mov / .mp4 / .mkv)";
        Assert.Equal($"Tape_01_CaptureRack_YYYYMMDD_HHmmss_DirectShow_Encoded_{tag}{ext}", naming.Preview(Label));
        Assert.Equal(Prefix + $"DirectShow_Encoded_{tag}.mkv", Path.GetFileName(naming.AvailablePath("clips", Label, Time)));
    }

    [Theory]
    [InlineData(null, null, "Video")]
    [InlineData("YUY2", 16, "YUY2_16bit-PCM")]
    [InlineData("NV12", 24, "NV12_24bit-PCM")]
    [InlineData("MJPG", 32, "MJPG_32bit-PCM")]
    public void NativeDirectShowKeepsNegotiatedAudioAndContainerOrder(string? video, int? bits, string tag)
    {
        var naming = CameraClipNaming.Input("DirectShow", video, bits, [".ts", ".mov", ".mp4", ".mkv"]);
        Assert.Equal("TS → MOV → MP4 → MKV", naming.ContainerOrder);
        Assert.Equal($"Tape_01_CaptureRack_YYYYMMDD_HHmmss_fff_DirectShow_{tag}.ts (.ts / .mov / .mp4 / .mkv)", naming.Preview(Label));
        Assert.Equal(Prefix + $"DirectShow_{tag}.mkv", Path.GetFileName(naming.AvailablePath("clips", Label, Time)));
    }

    [Theory]
    [InlineData("DirectShow", "MJPG")]
    [InlineData("V4L2", "MJPG")]
    [InlineData("AVFoundation", "MJPG")]
    public void SkipsEveryPublicationCandidateAndBothWritersWithoutChangingExistingFiles(string backend, string tag)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var naming = backend == "DirectShow"
                ? CameraClipNaming.Input(backend, tag, null, [".ts", ".mov", ".mp4", ".mkv"])
                : CameraClipNaming.FromPixelFormat(backend, tag, RecordingOutput.Native);
            var stem = Path.Combine(folder.FullName, Prefix + backend + "_" + tag);
            string Available() => naming.AvailablePath(folder.FullName, Label, Time);
            string[] occupied = [".ts", "_2.mov", "_3.mp4", "_4.mkv", "_5.mkv.partial", "_6.mkv.partial.mkv"];
            foreach (string suffix in occupied) File.WriteAllText(stem + suffix, "keep");
            Assert.Equal(stem + "_7.mkv", Available());
            Assert.Equal(occupied.Length, Directory.GetFiles(folder.FullName).Length);
            foreach (string suffix in occupied) Assert.Equal("keep", File.ReadAllText(stem + suffix));
            File.Delete(stem + "_2.mov");
            Assert.Equal(stem + "_2.mkv", Available());
            Assert.Equal(stem + ".mkv", CameraClipNaming.FromPixelFormat(backend, tag, RecordingOutput.Mpeg2)
                .AvailablePath(folder.FullName, Label, Time));
        }
        finally { folder.Delete(true); }
    }
}
