using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.UT;

public sealed class RecordingCheckpointTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("CaptureRack-checkpoint-");
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacingACheckpointWhileAnotherReaderHoldsIt(bool releaseReader)
    {
        string pending = Path.Combine(folder.FullName, "new.tmp");
        string journal = Path.Combine(folder.FullName, "capture.checkpoint.json");
        await File.WriteAllTextAsync(journal, "previous", Stop);
        await File.WriteAllTextAsync(pending, "next", Stop);
        Task replace;
        await using (File.OpenRead(journal))
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            replace = Task.Run(() =>
            {
                started.SetResult();
                RecordingFile.ReplaceCheckpoint(pending, journal);
            }, Stop);
            await started.Task.WaitAsync(Stop);
            if (!releaseReader)
            {
                var error = await Record.ExceptionAsync(() => replace.WaitAsync(TimeSpan.FromSeconds(5), Stop));
                Assert.True(error is IOException or UnauthorizedAccessException, $"{error}");
                Assert.Equal("previous", await File.ReadAllTextAsync(journal, Stop));
                Assert.Equal("next", await File.ReadAllTextAsync(pending, Stop));
                return;
            }
            await Task.Delay(50, Stop);
        }
        await replace.WaitAsync(TimeSpan.FromSeconds(5), Stop);
        Assert.Equal("next", await File.ReadAllTextAsync(journal, Stop));
        Assert.False(File.Exists(pending));
    }

    public void Dispose() => folder.Delete(recursive: true);
}
