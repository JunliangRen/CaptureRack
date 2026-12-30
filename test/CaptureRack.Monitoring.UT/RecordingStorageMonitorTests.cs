using System.Globalization;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RecordingStorageMonitorTests
{
    private static readonly string Folder = Path.GetFullPath("volume-fixture");
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("")]
    [InlineData("relative")]
    [InlineData("invalid\0name")]
    public async Task InvalidEditsDiscardTheLastMeasurementWithoutQuerying(string invalid)
    {
        int reads = 0;
        var monitor = new RecordingStorageMonitor(_ => { reads++; return (42, 100); });
        await monitor.RefreshAsync(Folder, () => { });
        Assert.True(monitor.Reading.Volume.HasValue);
        await monitor.RefreshAsync(invalid, () => throw new InvalidOperationException());
        Assert.Equal(1, reads);
        Assert.Null(monitor.Reading.Volume);
        var display = monitor.Reading.Display(invalid, _ => throw new InvalidOperationException(), key => key,
            CultureInfo.InvariantCulture);
        Assert.Equal(invalid.Length == 0 ? "ChooseStorage" : "StorageUnavailable", display.Footer);
        Assert.Null(display.Volume);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturningToSameFolderDuringSlowReadRejectsTheOldResult(bool leaveWorkspace)
    {
        int reads = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = new RecordingStorageMonitor(path =>
        {
            Assert.Equal(Folder, path);
            if (++reads > 1) return (30, 100);
            started.TrySetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop).GetAwaiter().GetResult();
            return (90, 100);
        });
        var published = new List<RecordingStorageReading>();
        void Show() => published.Add(monitor.Reading);
        var first = monitor.RefreshAsync(Folder, Show);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop);
            if (leaveWorkspace) monitor.Clear();
            else await monitor.RefreshAsync(Folder + "-other", Show);
            await monitor.RefreshAsync(Folder, Show);
            Assert.Null(monitor.Reading.Volume);
        }
        finally
        {
            release.TrySetResult();
            await first.WaitAsync(Stop);
        }
        Assert.Equal(2, reads);
        Assert.Equal(new RecordingStorageReading(Folder, (30, 100)), Assert.Single(published));
    }

    [Fact]
    public async Task RedrawUsesCurrentEncodingWithoutRequeryAndTimerRetriesAnOfflineVolume()
    {
        int queries = 0, updates = 0;
        var monitor = new RecordingStorageMonitor(_ => ++queries switch
        {
            1 => (2UL << 30, 4UL << 30),
            2 => throw new IOException("offline"),
            _ => (1UL << 30, 4UL << 30)
        });
        void Show() => updates++;
        await monitor.RefreshAsync(Folder, Show);
        await monitor.RefreshAsync(Folder, Show);
        Assert.Equal(1, updates);
        var old = monitor.Reading;
        var free = old.Display(Folder, RecordingCapacity.FreeSpaceOnly, key => key, CultureInfo.InvariantCulture);
        var low = old.Display(Folder, bytes => RecordingCapacity.WithLowTimeWarning(bytes, 42, 600), key => key,
            CultureInfo.InvariantCulture);
        Assert.Equal((50d, SpaceWarning.None), free.Volume);
        Assert.Equal((50d, SpaceWarning.Danger), low.Volume);
        Assert.Equal(1, queries);
        await monitor.RefreshAsync(Folder, Show, force: true);
        Assert.Equal(new RecordingStorageReading(Folder, null), monitor.Reading);
        await monitor.RefreshAsync(Folder, Show, force: true);
        Assert.Equal(3, updates);
        Assert.Equal((1UL << 30, 4UL << 30), monitor.Reading.Volume);
        monitor.Clear();
        Assert.Equal(default, monitor.Reading);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(50)]
    [InlineData(100)]
    public void SnapshotMatchesNativeDisplayAndCannotLabelADifferentDestination(int freeGiB)
    {
        ulong available = (ulong)freeGiB << 30;
        const ulong total = 100UL << 30;
        var measured = new RecordingStorageReading(Folder, (available, total));
        var expected = RecordingStorageDisplay.ForFolder(Folder, Folder, RecordingCapacity.FreeSpaceOnly(available),
            total, key => key, CultureInfo.InvariantCulture);
        Assert.Equal(expected, measured.Display(Folder, RecordingCapacity.FreeSpaceOnly, key => key, CultureInfo.InvariantCulture));
        var next = measured.Display(Folder + "-new", _ => throw new InvalidOperationException(), key => key,
            CultureInfo.InvariantCulture);
        Assert.Equal("StorageChecking", next.Inspector);
        Assert.Null(next.Volume);
    }
}
