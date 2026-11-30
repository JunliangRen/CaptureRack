using System.Text.Json.Nodes;
using CaptureRack.QualityControl;
using Xunit;

namespace CaptureRack.QualityControl.UT;

public sealed class EncodingReportPaddingTests
{
    [Theory]
    [InlineData("{}", 0)]
    [InlineData("""{"audioCodec":"mp2"}""", 0)]
    [InlineData("""{"audioCodec":"aac","audioTailPaddingSamples":481}""", 0)]
    [InlineData("""{"audioCodec":"mp2","audioTailPaddingSamples":99999}""", 0)]
    [InlineData("""{"audioCodec":"mp2","audioTailPaddingSamples":"481"}""", 0)]
    [InlineData("""{"audioCodec":"mp2","audioTailPaddingSamples":481}""", 481)]
    public void OnlyTheDeclaredLayerTwoFlushExtendsTheQcAllowance(string json, int expected)
    {
        Assert.Equal(expected, QcReports.DeclaredMp2TailPadding(JsonNode.Parse(json)!.AsObject()));
    }
}
