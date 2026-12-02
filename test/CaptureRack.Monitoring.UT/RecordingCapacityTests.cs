using System.Globalization;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RecordingCapacityTests
{
    private const ulong Available = 3UL << 29;
    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public void TestSignalRawEstimateUsesTheRecordedV210AndPcm16PacketLayout(int channels)
    {
        double rate = 1920d * 486 * 30000 / 1001 + channels * 48000 * 2;
        Assert.Equal(RecordingCapacity.AtRate(Available, rate),
            CaptureRack.Monitoring.Session.TestSignalRecording.EstimateCapacity(Available, new(), true, channels));
    }

    [Theory]
    [InlineData(RecordingOutput.H264, true)]
    [InlineData(RecordingOutput.H265, false)]
    [InlineData(RecordingOutput.Ffv1, true)]
    [InlineData(RecordingOutput.ProRes422Lt, true)]
    public void TestSignalSoftwareEstimateMatchesTheNativeProfileEstimate(RecordingOutput output, bool valid)
    {
        var encoding = new RecordingEncoding(output, 15000, AudioCodec: RecordingAudioCodec.Aac320);
        var rate = valid ? RecordingEncodingRules.EstimateSoftwareBytesPerSecond(output, 15000, 2, 16,
            RecordingAudioCodec.Aac320, 720, 486, 30000d / 1001, 48000) : null;
        Assert.Equal(RecordingCapacity.ForSoftware(Available, rate),
            CaptureRack.Monitoring.Session.TestSignalRecording.EstimateCapacity(Available, encoding, valid, 2));
    }

    private const string Free = "Free 1.5 GiB";

    private static string Resource(string key) => key switch
    {
        "StorageCapacity" => "Free {0} GiB",
        "StorageDuration" => "Duration {0}",
        "RfLowSpace" => "Low {0}",
        "HoursMinutes" => "{0}h {1}m",
        "Minutes" => "{0}m",
        _ => key
    };

    [Theory]
    [InlineData(false, "StorageNeedsMode")]
    [InlineData(true, "StorageWaitingForAutoMode")]
    public void PendingNativeModeShowsReasonInInspectorAndFreeSpaceInFooter(bool automatic, string reason)
    {
        Assert.Equal((Free, Free), RecordingCapacity.FreeSpaceOnly(Available).Format(Resource, CultureInfo.InvariantCulture));
        Assert.Equal(($"{Free} · {reason}", Free),
            RecordingCapacity.MissingVideoMode(Available, automatic).Format(Resource, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void UnknownSoftwareRateShowsVariableBitrateInBothLocations(double? rate)
    {
        var capacity = RecordingCapacity.ForSoftware(Available, rate);
        Assert.Equal(($"{Free} · EncodingVariableBitrateNote", "EncodingVariableBitrateNote"),
            capacity.Format(Resource, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(0, "UnderMinute")]
    [InlineData(59999, "UnderMinute")]
    [InlineData(60000, "1m")]
    [InlineData(3599999, "59m")]
    [InlineData(3600000, "1h 0m")]
    [InlineData(3719999, "1h 1m")]
    public void NativeAndSoftwareRatesFloorElapsedMinutes(long bytes, string duration)
    {
        var native = RecordingCapacity.AtRate((ulong)bytes, 1000);
        var software = RecordingCapacity.ForSoftware((ulong)bytes, 1000);
        var text = native.Format(Resource, CultureInfo.InvariantCulture);
        Assert.Equal("Duration " + duration, text.Footer);
        Assert.EndsWith(" · " + text.Footer, text.Inspector);
        Assert.Equal(text, software.Format(Resource, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(599.999, "Low 9m", SpaceWarning.Danger)]
    [InlineData(600, "Duration 10m", SpaceWarning.None)]
    [InlineData(600.001, "Duration 10m", SpaceWarning.None)]
    public void ReceiverLowTimeWarningUsesUnroundedSecondsEvenOnAnEmptyVolume(double seconds, string detail, SpaceWarning warning)
    {
        var capacity = RecordingCapacity.WithLowTimeWarning(Available, seconds, 600);
        Assert.Equal(($"{Free} · {detail}", detail), capacity.Format(Resource, CultureInfo.InvariantCulture));
        Assert.Equal((0d, warning), capacity.MeasureVolume(Available));
    }

    [Theory]
    [InlineData(0, 100, SpaceWarning.Danger)]
    [InlineData(4, 96, SpaceWarning.Danger)]
    [InlineData(5, 95, SpaceWarning.Caution)]
    [InlineData(14, 86, SpaceWarning.Caution)]
    [InlineData(15, 85, SpaceWarning.None)]
    [InlineData(100, 0, SpaceWarning.None)]
    [InlineData(110, 0, SpaceWarning.None)]
    public void VolumeUsesStrictFreeSpaceThresholdsAndClampsMeter(int available, double expectedUsage, SpaceWarning warning)
    {
        var capacity = RecordingCapacity.FreeSpaceOnly((ulong)available);
        Assert.Null(capacity.MeasureVolume(0));
        var (usedPercent, actualWarning) = capacity.MeasureVolume(100)!.Value;
        Assert.Equal(expectedUsage, usedPercent, 10);
        Assert.Equal(warning, actualWarning);
    }

    [Fact]
    public void CapacityUsesGiBAndSelectedDisplayCulture()
    {
        var text = RecordingCapacity.FreeSpaceOnly(Available).Format(Resource, CultureInfo.GetCultureInfo("fr-FR"));
        Assert.Equal(("Free 1,5 GiB", "Free 1,5 GiB"), text);
    }
}
