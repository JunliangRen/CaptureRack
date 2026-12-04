using CaptureRack.App;
using CaptureRack.Core;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class VideoSequenceTests
{
    [Theory]
    [InlineData(301u, 302u, 0L)]
    [InlineData(1u, 3u, 1L)]
    [InlineData(uint.MaxValue, 0u, 0L)]
    [InlineData(uint.MaxValue - 1, 2u, 3L)]
    [InlineData(0u, int.MaxValue, (long)int.MaxValue - 1)]
    public void CountsOnlySkippedForwardNumbers(uint first, uint next, long missing)
    {
        var counter = new VideoSequenceCounter();
        counter.Observe(first);
        counter.Observe(next);
        Assert.Equal(new VideoSequenceStats(2, 1, missing, 0, 0), counter.Snapshot());
    }

    [Theory]
    [InlineData(6u)]
    [InlineData(0x80000008u)]
    public void ReorderedOrAmbiguousNumbersDoNotManufactureMissingFrames(uint reordered)
    {
        var counter = new VideoSequenceCounter();
        foreach (var number in new uint[] { 8, 8, reordered, 9, 10 }) counter.Observe(number);
        Assert.Equal(new VideoSequenceStats(5, 1, 0, 1, 1), counter.Snapshot());
    }

    [Fact]
    public void UnnumberedFramesBreakComparisonAndAbsenceStaysUnknown()
    {
        var counter = new VideoSequenceCounter();
        counter.Observe(null);
        Assert.Null(counter.Snapshot());
        counter.Observe(0);
        Assert.Null(counter.Snapshot()?.MissingFrames);
        counter.Observe(null);
        counter.Observe(20);
        Assert.Equal(new VideoSequenceStats(2, 0, null, 0, 0), counter.Snapshot());
        counter.Observe(20);
        var metric = CameraTelemetry.SequenceGaps(counter.Snapshot(), key => key, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("—", metric.Value);
        Assert.Equal(TelemetrySeverity.Caution, metric.Severity);
    }

    [Fact]
    public void InputGapsPreviewSkipsAndWriterRejectionsHaveIndependentValues()
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var metric = CameraTelemetry.SequenceGaps(new(8, 7, 3, 0, 0), key => key, culture);
        var preview = CameraTelemetry.BuildLiveTelemetry(8, 8, 0, 2, key => key, culture, 0);
        Assert.Equal("3", metric.Value);
        Assert.Equal(TelemetrySeverity.Danger, metric.Severity);
        Assert.Equal("2", preview.Single(m => m.Id == "ds-skipped").Value);
        Assert.Equal("0", preview.Single(m => m.Id == "ds-record-rejected").Value);
    }
}
