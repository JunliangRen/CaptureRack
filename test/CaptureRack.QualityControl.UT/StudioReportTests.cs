using Xunit;

namespace CaptureRack.QualityControl.UT;

public sealed class StudioReportTests
{
    [Fact]
    public async Task JsonExportReplacesSelectedReportAndPreservesInputOnFailure()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(root.FullName, "tape.dv");
            var cancellation = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(source, "source", cancellation);
            var export = new QcJsonExport(source, ".dv-qc.json", "{\"value\":1}");
            Assert.Equal("tape.dv-qc.json", export.SuggestedFileName);
            var target = Path.Combine(root.FullName, export.SuggestedFileName);
            await File.WriteAllTextAsync(target, "old", cancellation);
            await export.SaveAsync(target, "input");
            Assert.Equal(export.Json, await File.ReadAllTextAsync(target, cancellation));
            await Assert.ThrowsAsync<IOException>(() => export.SaveAsync(source, "input"));
            Assert.Equal("source", await File.ReadAllTextAsync(source, cancellation));
            Assert.Empty(Directory.GetFiles(root.FullName, "*.tmp"));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("video", "movie.mkv")]
    [InlineData("log", "capture.json")]
    [InlineData("hash", "frame.md5")]
    [InlineData("report", "report.xml.gz")]
    [InlineData("rf-fifo", "movie.mkv.fifo.json")]
    [InlineData("missing", null)]
    public void ArtifactCommandsUseTheSelectedReport(string tag, string? expected)
    {
        var files = new QcReportFiles("movie.mkv", new(QcStatus.Passed, "", "capture.json", "frame.md5", "report.xml.gz", []));
        Assert.Equal(expected, files.ResolveArtifact(tag));
    }
}
