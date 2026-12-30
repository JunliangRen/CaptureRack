using CaptureRack.Recording;
using CaptureRack.SignalCapture;
using CaptureRack.Studio;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfTuningSelectionTests
{
    private static readonly RfDeviceChoice Adc = new("ddd", "Domesday", new("port", "3.2", 0x1209, 0x2347, null), null, false);
    private static readonly RfDeviceChoice Rtl = new("rtl", "RTL", null, new(1, "Receiver", null, null, null), true);
    private static readonly RfTuningSelection Defaults = new(0, 1_500_000, 1_024_000, true, 40, 40, false, null);

    [Theory]
    [InlineData(false, false, RfFileFormat.Raw, "_DdD_40.000msps.s16")]
    [InlineData(false, false, RfFileFormat.Ldf, "_DdD_40.000msps.ldf")]
    [InlineData(false, true, RfFileFormat.Flac, "_TestData_DdD_40.000msps.flac")]
    [InlineData(true, false, RfFileFormat.Raw, "_RTL-1500000Hz_IQ_1.024msps.cu8")]
    [InlineData(true, false, RfFileFormat.Flac, "_RTL-1500000Hz_IQ_1.024msps.flac")]
    [InlineData(true, true, RfFileFormat.Flac, "_RTL-1500000Hz_hifi_rf_16-bit_8.000msps.flac")]
    public void RfPreviewOmitsMillisecondsButSavedClipKeepsThem(bool rtl, bool rampOrHifi, RfFileFormat format, string suffix)
    {
        var input = new RfRecording(rtl ? null : Adc.Ddd, rtl ? Rtl.Rtl : null, false, 1_500_000,
            rtl && rampOrHifi, format, TestRamp: !rtl && rampOrHifi);
        const string reel = " Side:03 (B) ";
        var preview = input.PreviewName(reel);
        Assert.Equal("Side_03 (B)_CaptureRack_YYYYMMDD_HHmmss" + suffix, preview);
        Assert.Equal("CaptureRack_YYYYMMDD_HHmmss" + suffix, input.PreviewName(null));
        var path = RecordingPaths.BuildPrefix(reel, new DateTime(2026, 3, 4, 5, 6, 7, 8)) + input.Suffix;
        Assert.Equal("Side_03 (B)_CaptureRack_20260304_050607_008" + suffix, path);
        ClipFilenameCheck.Verify(preview, path, rf: true);
        Assert.Throws<InvalidDataException>(() => ClipFilenameCheck.Verify(preview.Replace("HHmmss", "HHmmss_fff"), path, rf: true));
    }

    [Theory]
    [InlineData(-1, -1)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 0)]
    public void SwitchingToRtlOnlySubstitutesLdf(int index, int rtlIndex)
    {
        Assert.Equal(index, RfTuningSelection.AvailableFormat(index, true));
        Assert.Equal(rtlIndex, RfTuningSelection.AvailableFormat(index, false));
        var requested = Defaults with { FormatIndex = index };
        Assert.Equal((Defaults with { FormatIndex = rtlIndex }).Recording(Rtl), requested.Recording(Rtl));
        Assert.Equal(index == 2, requested.Recording(Adc)?.Format == RfFileFormat.Ldf);
    }

    [Theory]
    [InlineData(40, 40, 0, RfFileFormat.Flac, 1)]
    [InlineData(40, 20, 1, RfFileFormat.Raw, 2)]
    [InlineData(40, 10, 2, RfFileFormat.Ldf, 4)]
    [InlineData(40, 5, 0, RfFileFormat.Flac, 8)]
    [InlineData(20, 20, 2, RfFileFormat.Ldf, 1)]
    [InlineData(20, 10, 1, RfFileFormat.Raw, 2)]
    [InlineData(20, 5, -1, RfFileFormat.Flac, 4)]
    public void DomesdayRequestCarriesFullNativeSettings(int hardware, int output, int index, RfFileFormat format, int decimation)
    {
        var selected = Defaults with { FormatIndex = index, HardwareMsps = hardware, OutputMsps = output, TestRamp = true, SwitchPattern = "0110" };
        var request = selected.Recording(Adc);
        Assert.Equal(new RfRecording(Adc.Ddd, null, hardware == 20, 1_500_000, true, format, true, "0110", decimation), request);
        Assert.Equal(output * 1_000_000, request!.Rate);
    }

    [Theory]
    [InlineData(true, 0, RfFileFormat.Flac, ".flac")]
    [InlineData(false, 0, RfFileFormat.Flac, ".flac")]
    [InlineData(true, 1, RfFileFormat.Raw, ".s16")]
    [InlineData(false, 1, RfFileFormat.Raw, ".cu8")]
    [InlineData(false, 2, RfFileFormat.Flac, ".flac")]
    public void RtlRequestKeepsModeFormatAndCustomTuning(bool hifi, int index, RfFileFormat format, string suffix)
    {
        var selection = Defaults with
        {
            Hifi = hifi,
            FrequencyHz = 1_600_001,
            RtlSampleRate = 1_150_000,
            FormatIndex = index,
            TestRamp = true,
            SwitchPattern = "1111",
            OutputMsps = 5
        };
        var request = selection.Recording(Rtl);
        Assert.Null(selection.RtlError);
        Assert.Equal(new RfRecording(null, Rtl.Rtl, false, 1_600_001, hifi, format, RtlSampleRate: 1_150_000), request);
        Assert.EndsWith(suffix, request!.Suffix);
    }

    [Theory]
    [InlineData(1_500_000, 1_024_000, true, null)]
    [InlineData(0, 1_024_000, false, "RtlInvalidTuning")]
    [InlineData(1_500_000, 900_000, false, "RtlInvalidTuning")]
    [InlineData(1_500_000, 3_200_001, false, "RtlInvalidTuning")]
    [InlineData(100_000_000, 1_024_000, true, "RtlUseIq")]
    [InlineData(100_000_000, 1_024_000, false, null)]
    public void TuningValidationIsIndependentOfDisplayingRequestedRate(uint frequency, int rate, bool hifi, string? error)
    {
        var selection = Defaults with { FrequencyHz = frequency, RtlSampleRate = rate, Hifi = hifi };
        Assert.Equal(error, selection.RtlError);
        Assert.Equal(rate, selection.Recording(Rtl)!.HardwareRate);
    }

    [Fact]
    public void FileOrMissingReceiverDoesNotProduceARequest()
    {
        Assert.Null(Defaults.Recording(null));
        Assert.Null(Defaults.Recording(new("file", "File", null, null, false, true)));
        Assert.Null(Defaults.Recording(new("missing", "Missing", null, null, false)));
    }
}
