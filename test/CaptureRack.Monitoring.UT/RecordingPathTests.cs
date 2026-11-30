using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RecordingPathTests
{
    [Theory]
    [InlineData("a:b", "a_b")]
    [InlineData(" Tape/04\\Side?A. ", "Tape_04_Side_A")]
    [InlineData(" ._ ", "")]
    public void UsesPortableVolumeLabels(string label, string expected) =>
        Assert.Equal(expected, RecordingPaths.SanitizeLabel(label));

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
