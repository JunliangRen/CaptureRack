using System.Globalization;
using CaptureRack.App;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraTelemetryTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly string[] InitialValues = ["0", "0", "0", "—"];
    private static string Label(string key) => "camera/" + key;

    [Theory]
    [InlineData(0)]
    [InlineData(37)]
    public void NoNegotiatedVideoMatchesNativeIdleEvenWithRetainedStatistics(long skips)
    {
        var stale = CameraTelemetry.SequenceGaps(new(10, 9, 4, 0, 0), Label, Culture);
        var actual = CameraTelemetry.ForPreview(null, skips, Label, Culture, stale);
        Assert.Equal(CameraTelemetry.IdleMetrics(Label), actual);
        Assert.Equal(4, actual.Count);
        Assert.All(actual, metric => Assert.Equal("—", metric.Value));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 0, null)]
    [InlineData(1250, 0, 0, 0, 0, 0L)]
    [InlineData(1250, 1246, 2, 2, 3, 0L)]
    [InlineData(1300, 1280, 0, 20, 0, 4L)]
    [InlineData(4, 4, 0, 0, 2, null)]
    public void NegotiatedCountersMatchPreviousDirectShowValuesAndSeverities(
        long received, long decoded, long unreadable, long replaced, long display, long? rejected)
    {
        var counters = new CameraPreviewCounters(received, decoded, unreadable, replaced, rejected);
        var expected = CameraTelemetry.BuildLiveTelemetry(received, decoded, unreadable,
            replaced + display, Label, Culture, rejected);
        var actual = CameraTelemetry.ForPreview(counters, display, Label, Culture);
        Assert.Equal(expected, actual);
        Assert.Equal(received.ToString("N0", Culture), actual[0].Value);
        Assert.Equal(decoded.ToString("N0", Culture), actual[1].Value);
        Assert.Equal(unreadable > 0, actual.Any(m => m.Id == "ds-unreadable"));
        Assert.Equal((display + replaced).ToString("N0", Culture), actual[^2].Value);
        Assert.Equal(rejected?.ToString("N0", Culture) ?? "—", actual[^1].Value);
    }

    [Theory]
    [InlineData("camera-sequence-gaps")]
    [InlineData("camera-input-drops")]
    public void InputLossIsIndependentAndDoesNotSurviveStopOrReopen(string id)
    {
        var input = new TelemetryMetric(id, Label(id), "7", TelemetrySeverity.Danger);
        var active = CameraTelemetry.ForPreview(new(100, 98, 1, 1, 0), 2, Label, Culture, input);
        Assert.Same(input, active[^1]);
        Assert.Equal("0", active[^2].Value);
        Assert.Equal("3", active[^3].Value);
        Assert.Equal(TelemetrySeverity.Caution, active[^3].Severity);
        Assert.Equal("1", active[^4].Value);
        Assert.Equal(TelemetrySeverity.Danger, active[^4].Severity);
        Assert.Equal(CameraTelemetry.IdleMetrics(Label), CameraTelemetry.ForPreview(null, 2, Label, Culture, input));
        var reopened = CameraTelemetry.ForPreview(new(0, 0, 0, 0, null), 0, Label, Culture);
        Assert.Equal(InitialValues, reopened.Select(m => m.Value));
    }
}
