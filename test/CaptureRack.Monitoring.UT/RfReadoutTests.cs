using System.Globalization;
using CaptureRack.App;
using CaptureRack.SignalCapture;
using CaptureRack.Studio;
using VHSDecode.Preview;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfReadoutTests
{
    private static readonly RfUsbDevice Ddd = new("port", "Domesday", 0x1209, 0x2347, null);
    private static readonly RtlSdrDevice Rtl = new(0, "RTL", null, null, null);
    private static RfRecording Adc => new(Ddd, null, false, 0, false, RfFileFormat.Flac);
    private static RfRecording Iq => new(null, Rtl, false, 1_500_000, false, RfFileFormat.Raw);

    [Theory]
    [InlineData(false, 1, 40, 40)]
    [InlineData(false, 4, 40, 10)]
    [InlineData(true, 1, 20, 20)]
    [InlineData(true, 4, 20, 5)]
    public void DomesdayReportsInputAndPublishedRate(bool half, int decimation, int input, int output)
    {
        var source = RfReadoutSource.FromReceiver(Adc with { HalfRate = half, SoftwareDecimation = decimation });
        Assert.Equal(new RfReadoutSource(output * 1_000_000, input * 1_000_000, false, true), source);
        Assert.Equal([$"{output} MSPS", "—", "—"], source.Metrics(null, false, null, key => key, CultureInfo.InvariantCulture).Select(m => m.Value));
    }

    [Theory]
    [InlineData(true, "8 MSPS")]
    [InlineData(false, "1,024 MSPS")]
    public void RtlAlwaysMeasuresBothInputChannels(bool realRf, string output)
    {
        var source = RfReadoutSource.FromReceiver(Iq with { RealRf = realRf });
        Assert.True(source.IsIq);
        Assert.Equal(1_024_000, source.InputRate);
        Assert.False(source.HasFifo);
        var iq = new RfMeasurement(2000, 128, new(-128, 127, 1, 1024, []), new(-128, 127, 2, 3, []));
        var metrics = source.Metrics(iq, true, null, key => key, CultureInfo.GetCultureInfo("de-DE"));
        Assert.Equal([output, "1.027"], metrics.Select(m => m.Value));
        Assert.Equal(TelemetrySeverity.Caution, metrics[1].Severity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FileRatesUseTheSignalSampleRate(bool iq)
    {
        var file = new RfPlaybackFile("test.flac", 1000, 8_000_000, iq, 48000);
        Assert.Equal(new RfReadoutSource(file.Rate, file.Rate, iq, false), RfReadoutSource.FromFile(file));
        Assert.Equal(default, RfReadoutSource.FromFile(null));
        Assert.Equal(default, RfReadoutSource.FromReceiver(null));
    }

    [Theory]
    [InlineData(0x1209, 0x2347, true)]
    [InlineData(0x1209, 0x1234, false)]
    [InlineData(0x04b4, 0x00f1, false)]
    public void OnlyProtocolDeviceHasFifo(int vendor, int product, bool fifo) =>
        Assert.Equal(fifo, RfReadoutSource.FromReceiver(Adc with
        {
            Ddd = Ddd with { VendorId = (ushort)vendor, ProductId = (ushort)product }
        }).HasFifo);

    [Theory]
    [InlineData(false, false, 0, "0", TelemetrySeverity.Normal)]
    [InlineData(true, false, 0, "—", TelemetrySeverity.Caution)]
    [InlineData(false, true, 0, "—", TelemetrySeverity.Caution)]
    [InlineData(false, true, 128, "≥128", TelemetrySeverity.Danger)]
    [InlineData(false, false, 128, "128", TelemetrySeverity.Danger)]
    public void FifoStatusAndDecoderLockRemainIndependent(bool disabled, bool limited, long lost, string value, TelemetrySeverity severity)
    {
        var fifo = new FifoReading(default, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, limited) { ObservedDroppedSamples = lost };
        var reading = new RfMeasurement(4096, 512, new(-512, 511, 40, 4, []), null, fifo, disabled);
        var metrics = RfReadoutSource.FromReceiver(Adc).Metrics(reading, false, new PreviewLockStatus(true, false, null, true),
            key => key, CultureInfo.InvariantCulture);
        Assert.Equal(["rf-rate", "rf-clips", "rf-fifo-lost", "rf-locks"], metrics.Select(m => m.Id));
        Assert.Equal(("4", TelemetrySeverity.Normal), (metrics[1].Value, metrics[1].Severity));
        Assert.Equal((value, severity), (metrics[2].Value, metrics[2].Severity));
        Assert.Equal(("H ✓  V ×  A ✓", TelemetrySeverity.Caution), (metrics[3].Value, metrics[3].Severity));
    }

    [Fact]
    public void MeasurementIdentityFollowsPhysicalInput()
    {
        Assert.True(RfReadoutSource.SameInput(Adc, Adc with { SoftwareDecimation = 2, Format = RfFileFormat.Raw }));
        Assert.True(RfReadoutSource.SameInput(Iq, Iq with { RealRf = true }));
        Assert.False(RfReadoutSource.SameInput(Adc, null));
        Assert.False(RfReadoutSource.SameInput(Adc, Adc with { HalfRate = true }));
        Assert.False(RfReadoutSource.SameInput(Adc, Adc with { Ddd = Ddd with { InstanceId = "other" } }));
        Assert.False(RfReadoutSource.SameInput(Iq, Iq with { Frequency = 1_600_000 }));
        Assert.False(RfReadoutSource.SameInput(Iq, Iq with { RtlSampleRate = 2_400_000 }));
        Assert.False(RfReadoutSource.SameInput(Iq, Adc));
    }
}
