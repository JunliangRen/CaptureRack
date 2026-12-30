using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DeckLinkCapacityTests
{
    private const ulong Available = 50UL << 30;
    private static readonly VideoMode Ntsc = new(1, "NTSC", 720, 486, 1001, 30000, 0);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeModeSelectionDistinguishesAutomaticFromMissing(bool automatic) =>
        Assert.Equal(RecordingCapacity.MissingVideoMode(Available, automatic),
            DeckLinkClip.NativeCapacity(Available, null, automatic, CapturePixelFormat.V210, CaptureAudioFormat.Pcm16, 2));

    [Theory]
    [InlineData(CapturePixelFormat.Uyvy, 720, 1440, CaptureAudioFormat.Pcm16, 2)]
    [InlineData(CapturePixelFormat.V210, 720, 1920, CaptureAudioFormat.Pcm16, 8)]
    [InlineData(CapturePixelFormat.V210, 722, 2048, CaptureAudioFormat.Pcm32, 16)]
    [InlineData(CapturePixelFormat.V210, 1920, 5120, CaptureAudioFormat.Pcm32, 2)]
    public void NativeRatesIncludeV210RowPaddingAndPcm(CapturePixelFormat pixel, int width, int rowBytes,
        CaptureAudioFormat audio, uint channels)
    {
        var mode = Ntsc with { Width = width };
        double rate = rowBytes * 486 * (30000d / 1001) + 48000 * channels * ((uint)audio / 8d);
        Assert.Equal(RecordingCapacity.AtRate(Available, rate),
            DeckLinkClip.NativeCapacity(Available, mode, true, pixel, audio, channels));
    }

    [Theory]
    [InlineData(RecordingOutput.H264, RecordingAudioCodec.Pcm, 0, 0)]
    [InlineData(RecordingOutput.Av1, RecordingAudioCodec.Pcm, 8, 1536000)]
    [InlineData(RecordingOutput.H265, RecordingAudioCodec.Aac320, 2, 40000)]
    [InlineData(RecordingOutput.Mpeg2, RecordingAudioCodec.Mp2384, 2, 48000)]
    public void SoftwareRateIncludesTheSelectedAudio(RecordingOutput output, RecordingAudioCodec codec, uint channels, int bytes)
    {
        var encoding = new RecordingEncoding(output, 15000, AudioCodec: codec);
        Assert.Equal((1875000 + bytes) * 1.03, DeckLinkClip.EstimateSoftwareRate(encoding, null, CaptureAudioFormat.Pcm32, channels));
    }

    [Theory]
    [InlineData(RecordingOutput.ProRes422, 147)]
    [InlineData(RecordingOutput.ProRes422Lt, 102)]
    public void ProResUsesTheDetectedGeometryAndFallsBackForUnknownCadence(RecordingOutput output, double mbps)
    {
        var encoding = new RecordingEncoding(output);
        var hd = Ntsc with { Width = 1920, Height = 1080, FrameDuration = 1, TimeScale = 50 };
        double? Rate(VideoMode? mode) => DeckLinkClip.EstimateSoftwareRate(encoding, mode, CaptureAudioFormat.Pcm16, 0);
        Assert.Equal(mbps * (50 / 29.97) * 125000 * 1.03, Rate(hd)!.Value, 6);
        Assert.Equal(Rate(null), Rate(Ntsc with { FrameDuration = 0 }));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public void SharedTestSignalCapacityMatchesPriorWinUiInputsForAllProfiles(int channels)
    {
        foreach (var output in Enum.GetValues<RecordingOutput>())
            foreach (var audio in Enum.GetValues<RecordingAudioCodec>())
            {
                var encoding = new RecordingEncoding(output, 15000, AudioCodec: audio);
                var reference = encoding.IsSoftware
                    ? RecordingCapacity.ForSoftware(Available, RecordingEncodingRules.EstimateSoftwareBytesPerSecond(
                        output, 15000, (uint)channels, 16, audio, Ntsc.Width, Ntsc.Height, Ntsc.FramesPerSecond))
                    : RecordingCapacity.AtRate(Available, DeckLinkCapture.EstimateRecordingBytesPerSecond(
                        Ntsc, CapturePixelFormat.V210, CaptureAudioFormat.Pcm16, (uint)channels));
                Assert.Equal(reference, TestSignalRecording.EstimateCapacity(Available, encoding, true, channels));
            }
    }
}
