using CaptureRack.Monitoring.Rf;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfMeterReadingsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachPaintConsumesExtremesAndRetainsLatestReport(bool iq)
    {
        var meter = new RfMeterReadings();
        Assert.Null(meter.Latest);
        Assert.Null(meter.TakeMeasurement());
        var first = new RfMeasurement(4, 128, new(-128, 9, 1, 1, [1], NegativeClips: 1),
            iq ? new(-2, 127, 4, 1, [7], PositiveClips: 1) : null);
        var second = new RfMeasurement(8, 128,
            new RfLevels(-5, 19, 2, 1, [5], NegativeClips: 1) { NegativeShortPeak = 4 },
            iq ? new RfLevels(-15, 26, 6, 1, [2], PositiveClips: 1) { PositiveShortPeak = 17 } : null,
            FifoDisabled: true);
        meter.Report(first);
        meter.Report(second);
        Assert.Same(second, meter.Latest);
        var consumed = Assert.IsType<RfMeasurement>(meter.TakeMeasurement());
        Assert.Equal(second with { A = second.A with { Min = -128 }, B = second.B is { } q ? q with { Max = 127 } : null }, consumed);
        Assert.Null(meter.TakeMeasurement());
        Assert.Same(second, meter.Latest);
        meter.Report(second);
        Assert.Same(second, meter.TakeMeasurement());
        meter.Report(first);
        meter.Clear();
        Assert.Null(meter.Latest);
        Assert.Null(meter.TakeMeasurement());
        meter.Report(second);
        Assert.Same(second, meter.TakeMeasurement());
    }

    [Fact]
    public async Task ConcurrentPaintsConsumeDisjointIntervalsWithTheLatestTrace()
    {
        var meter = new RfMeterReadings();
        const int count = 2000;
        var firstReport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstPaint = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var producer = Task.Run(async () =>
        {
            for (int index = 1; index <= count; index++)
            {
                int peak = index % 23;
                meter.Report(new(index, 4096, new(-peak, peak, index, index, [index]), null));
                if (index == 1)
                {
                    firstReport.SetResult();
                    await firstPaint.Task.WaitAsync(TestContext.Current.CancellationToken);
                }
            }
        }, TestContext.Current.CancellationToken);
        long last = 0;
        await firstReport.Task.WaitAsync(TestContext.Current.CancellationToken);
        try { Consume(); }
        finally { firstPaint.SetResult(); }
        while (!producer.IsCompleted)
        {
            Consume();
            await Task.Yield();
        }
        await producer;
        Consume();
        Assert.Equal(count, last);
        Assert.Null(meter.TakeMeasurement());

        void Consume()
        {
            if (meter.TakeMeasurement() is not { } reading) return;
            Assert.True(reading.Frames > last);
            int peak = Enumerable.Range((int)last + 1, (int)(reading.Frames - last)).Max(index => index % 23);
            Assert.Equal(peak, reading.A.Max);
            Assert.Equal(-peak, reading.A.Min);
            Assert.Equal(reading.Frames, reading.A.Trace[0]);
            Assert.True(meter.Latest!.Frames >= reading.Frames);
            last = reading.Frames;
        }
    }
}
