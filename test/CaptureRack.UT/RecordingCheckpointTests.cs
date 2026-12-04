using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.UT;

public sealed class RecordingCheckpointTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("CaptureRack-checkpoint-");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplacingACheckpointWhileAnotherReaderHoldsIt(bool releaseReader)
    {
        string pending = Path.Combine(folder.FullName, "new.tmp");
        string journal = Path.Combine(folder.FullName, "capture.checkpoint.json");
        File.WriteAllText(journal, "previous");
        File.WriteAllText(pending, "next");
        using var reader = File.OpenRead(journal);
        var delays = new List<int>();
        var error = Record.Exception(() => RecordingFile.ReplaceCheckpoint(pending, journal, delay =>
        {
            // File.Move has already encountered the real sharing conflict on this thread.
            delays.Add(delay);
            Assert.InRange(delays.Count, 1, 5);
            if (releaseReader) reader.Dispose();
        }));

        Assert.NotEmpty(delays);
        if (releaseReader)
        {
            Assert.Null(error);
            Assert.Equal("next", File.ReadAllText(journal));
            Assert.False(File.Exists(pending));
        }
        else
        {
            Assert.True(error is IOException or UnauthorizedAccessException, $"{error}");
            Assert.Equal([10, 20, 40, 80, 160], delays);
            Assert.Equal("previous", File.ReadAllText(journal));
            Assert.Equal("next", File.ReadAllText(pending));
        }
    }

    [Fact]
    public void MissingPendingFilePreservesCheckpointWithoutRetry()
    {
        string pending = Path.Combine(folder.FullName, "missing.tmp");
        string journal = Path.Combine(folder.FullName, "capture.checkpoint.json");
        File.WriteAllText(journal, "previous");
        Assert.Throws<FileNotFoundException>(() => RecordingFile.ReplaceCheckpoint(pending, journal,
            _ => Assert.Fail("A missing staging file cannot be recovered by waiting.")));
        Assert.Equal("previous", File.ReadAllText(journal));
    }

    public void Dispose() => folder.Delete(recursive: true);
}
