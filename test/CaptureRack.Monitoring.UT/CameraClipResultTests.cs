using CaptureRack.Monitoring.Session;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraClipResultTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();

    public void Dispose() => folder.Delete(true);

    private static string Label(string key) => key switch
    {
        "DsRecordSaved" => "saved {0}",
        "DsRecordPartial" => "partial {0} {1}",
        "DsRecordError" => "failed {0}",
        "DsReportWriteFailed" => "no report {0} {1}",
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    [Theory]
    [InlineData(RecordingOutput.Native, ".recording.json")]
    [InlineData(RecordingOutput.Ffv1, ".encoding.json")]
    public void PublishedContainerChoosesOnlyItsOwnReport(RecordingOutput output, string suffix)
    {
        var path = Path.Combine(folder.FullName, "clip.mov");
        File.WriteAllText(path, "media");
        string partial = Path.ChangeExtension(path, ".mkv.partial");
        CameraClipResult Read(string? reportError = null) =>
            CameraClipResult.Resolve(new(output), path, partial, reportError, null);

        File.WriteAllText(partial + ".checkpoint.json", "old");
        Assert.Null(Read().ReportPath);
        File.WriteAllText(path + ".recording.json", "native");
        File.WriteAllText(path + ".encoding.json", "encoded");
        var saved = Read();
        Assert.Equal(path, saved.PublishedPath);
        Assert.Null(saved.PartialPath);
        Assert.Equal(path + suffix, saved.ReportPath);
        Assert.Equal($"saved {path}", saved.Detail(Label));

        var failed = Read("disk full");
        Assert.Null(failed.ReportPath);
        Assert.Equal(path, failed.PublishedPath);
        Assert.Equal($"no report {path} disk full", failed.Detail(Label));
    }

    [Theory]
    [InlineData(RecordingOutput.Native, ".mkv.partial", ".recording.json")]
    [InlineData(RecordingOutput.H264, ".mkv.partial.mkv", ".checkpoint.json")]
    public void InterruptedClipPreservesTheWriterErrorAndExistingEvidence(RecordingOutput output, string suffix, string report)
    {
        string partial = Path.Combine(folder.FullName, "clip" + suffix);
        var failure = new IOException("input lost");
        CameraClipResult Read(string? reportError = null) =>
            CameraClipResult.Resolve(new(output), null, partial, reportError, failure);

        var missing = Read();
        Assert.Null(missing.PartialPath);
        Assert.Null(missing.ReportPath);
        Assert.Equal("failed input lost", missing.Detail(Label));
        File.WriteAllText(partial, "retained");
        string unrelated = output == RecordingOutput.Native ? ".checkpoint.json" : ".recording.json";
        File.WriteAllText(partial + unrelated, "other writer");
        Assert.Null(Read().ReportPath);
        File.WriteAllText(partial + report, "evidence");
        var interrupted = Read();
        Assert.Null(interrupted.PublishedPath);
        Assert.Same(failure, interrupted.Error);
        Assert.Equal(partial, interrupted.PartialPath);
        Assert.Equal(partial + report, interrupted.ReportPath);
        Assert.Equal($"partial {partial} input lost", interrupted.Detail(Label));
        var failed = Read("report failed");
        Assert.Null(failed.ReportPath);
        Assert.Equal(interrupted.Detail(Label), failed.Detail(Label));
    }

    [Fact]
    public void OpenFailureDoesNotClaimAPartialOrReport()
    {
        var result = CameraClipResult.Resolve(new(), null, null, null, new IOException("busy"));
        Assert.Null(result.PublishedPath);
        Assert.Null(result.PartialPath);
        Assert.Null(result.ReportPath);
        Assert.Equal("failed busy", result.Detail(Label));
    }
}
