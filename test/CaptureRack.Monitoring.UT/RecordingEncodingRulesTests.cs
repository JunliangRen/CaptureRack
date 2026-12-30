using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RecordingEncodingRulesTests
{
    [Theory]
    [InlineData(RecordingOutput.H264)]
    [InlineData(RecordingOutput.H265)]
    [InlineData(RecordingOutput.Av1)]
    [InlineData(RecordingOutput.Mpeg2)]
    [InlineData(RecordingOutput.Ffv1)]
    [InlineData(RecordingOutput.ProRes422Lt)]
    [InlineData(RecordingOutput.ProRes422)]
    public void SoftwarePreferenceIsIndependentOfTheActiveStream(RecordingOutput output)
    {
        foreach (var audio in Enum.GetValues<RecordingAudioCodec>())
        {
            var preference = RecordingEncodingRules.RememberSoftware(new(), output, audio, " 23750 ", " 4.1 ", true);
            Assert.Equal(new RecordingEncoding(output, 23750, "4.1", true, audio), preference);
            Assert.True(RecordingEncodingRules.IsSoftwarePreference(preference));
            var (native, valid) = RecordingEncodingRules.ReadSelection(RecordingOutput.Native, audio,
                8, 48000, "23750", "4.1", true);
            Assert.True(valid);
            Assert.Equal(new RecordingEncoding(AudioCodec: audio == RecordingAudioCodec.Mp2384 ?
                RecordingAudioCodec.Pcm : audio), native);
            Assert.False(RecordingEncodingRules.IsSoftwarePreference(native));
        }
    }

    [Theory]
    [InlineData(RecordingOutput.Native, "25000")]
    [InlineData((RecordingOutput)999, "25000")]
    [InlineData(RecordingOutput.H264, "1000001")]
    [InlineData(RecordingOutput.Mpeg2, "bad")]
    public void UnfinishedEditorRetainsTheLastValidProfile(RecordingOutput output, string rate)
    {
        var previous = new RecordingEncoding(RecordingOutput.H265, 18000, "5", true, RecordingAudioCodec.Mp2384);
        Assert.Same(previous, RecordingEncodingRules.RememberSoftware(previous, output, RecordingAudioCodec.Pcm, rate, "", false));
    }

    [Theory]
    [InlineData(RecordingOutput.ProRes422, "bad")]
    [InlineData(RecordingOutput.Ffv1, "-1")]
    [InlineData(RecordingOutput.Av1, "")]
    public void AutomaticOrHiddenRateCanStillSaveTheVideoCodec(RecordingOutput output, string rate)
    {
        var previous = new RecordingEncoding(RecordingOutput.H265, 18000);
        var current = RecordingEncodingRules.RememberSoftware(previous, output, RecordingAudioCodec.Aac320, rate, "", false);
        Assert.Equal(new RecordingEncoding(output, null, "", false, RecordingAudioCodec.Aac320), current);
    }

    [Theory]
    [InlineData(null, true, null)]
    [InlineData(" \t", true, null)]
    [InlineData(" 0001 ", true, 1)]
    [InlineData("25000", true, 25000)]
    [InlineData("1000000", true, 1000000)]
    [InlineData("1000001", false, null)]
    [InlineData("0", false, null)]
    [InlineData("-1", false, null)]
    [InlineData("+2", false, null)]
    [InlineData("1,000", false, null)]
    [InlineData("2.5", false, null)]
    [InlineData("25M", false, null)]
    [InlineData("2147483648", false, null)]
    public void BitrateUsesUnsignedDecimalKilobitsOrAuto(string? text, bool valid, int? kbps) =>
        Assert.Equal((valid, kbps), RecordingEncodingRules.ValidateBitrateText(text));

    [Theory]
    [InlineData(RecordingOutput.Native, "Native", false, false, RecordingAudioCodec.Flac8)]
    [InlineData(RecordingOutput.Ffv1, "Encoded_FFV1", false, false, RecordingAudioCodec.Flac8)]
    [InlineData(RecordingOutput.ProRes422Lt, "Encoded_ProRes422LT", false, false, RecordingAudioCodec.Pcm)]
    [InlineData(RecordingOutput.ProRes422, "Encoded_ProRes422", false, false, RecordingAudioCodec.Pcm)]
    [InlineData(RecordingOutput.H264, "Encoded_H264", true, false, RecordingAudioCodec.Pcm)]
    [InlineData(RecordingOutput.H265, "Encoded_H265", true, true, RecordingAudioCodec.Pcm)]
    [InlineData(RecordingOutput.Av1, "Encoded_AV1", true, true, RecordingAudioCodec.Pcm)]
    [InlineData(RecordingOutput.Mpeg2, "Encoded_MPEG2", true, false, RecordingAudioCodec.Pcm)]
    public void IndependentAudioSelectionRetainsVideoProfileAndLegacyDefaults(RecordingOutput output, string videoTag,
        bool configurableBitrate, bool progressiveOnly, RecordingAudioCodec legacyPreference)
    {
        Assert.Equal(legacyPreference, RecordingEncodingRules.RestoreAudioPreference(output, null));
        Assert.Equal(RecordingAudioCodec.Pcm, RecordingEncodingRules.RestoreAudioPreference(output, (RecordingAudioCodec)99));
        Assert.Equal(configurableBitrate, RecordingEncoding.HasVideoBitrate(output));
        Assert.Equal(output == RecordingOutput.Mpeg2 ? 12000 : 8000, RecordingEncoding.DefaultVideoKbps(output));

        foreach (bool? sourceInterlaced in new bool?[] { null, false, true })
            foreach (var deinterlace in new[] { false, true })
                Assert.Equal(progressiveOnly && sourceInterlaced == true && !deinterlace,
                    RecordingEncodingRules.RequiresProgressiveDeinterlaceWarning(output, sourceInterlaced, deinterlace));

        foreach (var codec in Enum.GetValues<RecordingAudioCodec>())
        {
            var (encoding, valid) = RecordingEncodingRules.ReadSelection(output, codec, 2, 48000, " 25000 ", " 4.1 ", true);
            Assert.True(valid);
            Assert.Equal(new RecordingEncoding(output, configurableBitrate ? 25000 : null,
                configurableBitrate ? "4.1" : null, configurableBitrate, codec), encoding);
            Assert.Equal(videoTag, encoding.FileTagForAudioChannels(0));
            var suffix = codec switch
            {
                RecordingAudioCodec.Flac8 => "_FLAC8",
                RecordingAudioCodec.Aac320 => "_AAC320",
                RecordingAudioCodec.Mp2384 => "_MP2_384",
                _ => output == RecordingOutput.Ffv1 ? "_PCM" : ""
            };
            Assert.Equal(output == RecordingOutput.Native ? videoTag : videoTag + suffix, encoding.FileTag);
            Assert.Equal(codec, RecordingEncodingRules.RestoreAudioPreference(output, codec));
        }

        var (invalid, bitrateValid) = RecordingEncodingRules.ReadSelection(output, legacyPreference, 2, 48000, "bad", "  ", true);
        Assert.Equal(!configurableBitrate, bitrateValid);
        Assert.Null(invalid.VideoKbps);
        Assert.Null(invalid.Level);
    }

    [Theory]
    [InlineData(RecordingAudioCodec.Pcm, 0, 0, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Pcm, 16, 192000, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Flac8, 0, 48000, RecordingAudioSupport.UnsupportedChannels)]
    [InlineData(RecordingAudioCodec.Flac8, 1, 8000, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Flac8, 8, 192000, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Flac8, 9, 48000, RecordingAudioSupport.UnsupportedChannels)]
    [InlineData(RecordingAudioCodec.Aac320, 1, 12345, RecordingAudioSupport.UnsupportedChannels)]
    [InlineData(RecordingAudioCodec.Aac320, 2, 32000, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Aac320, 8, 44100, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Aac320, 8, 48000, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Aac320, 8, 64000, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Aac320, 2, 88200, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Aac320, 2, 96000, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Aac320, 2, 24000, RecordingAudioSupport.UnsupportedSampleRate)]
    [InlineData(RecordingAudioCodec.Aac320, 9, 96000, RecordingAudioSupport.UnsupportedChannels)]
    [InlineData(RecordingAudioCodec.Mp2384, 1, 44100, RecordingAudioSupport.UnsupportedChannels)]
    [InlineData(RecordingAudioCodec.Mp2384, 2, 32000, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Mp2384, 2, 44100, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Mp2384, 2, 48000, RecordingAudioSupport.Supported)]
    [InlineData(RecordingAudioCodec.Mp2384, 2, 64000, RecordingAudioSupport.UnsupportedSampleRate)]
    [InlineData(RecordingAudioCodec.Mp2384, 3, 0, RecordingAudioSupport.UnsupportedChannels)]
    public void RecordingFallsBackToPcmButKeepsUserPreference(RecordingAudioCodec preferred, int channels, int rate,
        RecordingAudioSupport support)
    {
        Assert.Equal(support, RecordingEncodingRules.AudioSupport(preferred, channels, rate));
        var supported = support == RecordingAudioSupport.Supported;
        Assert.Equal(supported, RecordingEncoding.SupportsAudio(preferred, channels, rate));
        var effective = supported ? preferred : RecordingAudioCodec.Pcm;
        Assert.Equal(effective, RecordingEncodingRules.SelectAudioCodec(preferred, channels, rate));
        var (active, _) = RecordingEncodingRules.ReadSelection(RecordingOutput.Ffv1, preferred, channels, rate, null, null, false);
        var (saved, _) = RecordingEncodingRules.ReadSelection(RecordingOutput.Ffv1, preferred, channels, rate, null, null, false, savePreference: true);
        Assert.Equal(effective, active.AudioCodec);
        Assert.Equal(preferred, saved.AudioCodec);
    }

    [Theory]
    [InlineData(RecordingOutput.Native, RecordingAudioCodec.Aac320, 0, 0, false, false, false, false, false, null)]
    [InlineData(RecordingOutput.Native, RecordingAudioCodec.Aac320, 16, 48000, false, false, false, false, false, RecordingAudioSupport.UnsupportedChannels)]
    [InlineData(RecordingOutput.H264, RecordingAudioCodec.Flac8, 0, 48000, true, false, true, false, false, null)]
    [InlineData(RecordingOutput.ProRes422, RecordingAudioCodec.Mp2384, 2, 48000, true, true, false, false, true, null)]
    [InlineData(RecordingOutput.Ffv1, RecordingAudioCodec.Flac8, 16, 48000, true, true, false, true, false, RecordingAudioSupport.UnsupportedChannels)]
    [InlineData(RecordingOutput.Av1, RecordingAudioCodec.Aac320, 2, 0, true, true, true, true, false, null)]
    [InlineData(RecordingOutput.H265, RecordingAudioCodec.Aac320, 1, 0, true, true, true, true, false, RecordingAudioSupport.UnsupportedChannels)]
    [InlineData(RecordingOutput.Mpeg2, RecordingAudioCodec.Mp2384, 2, 96000, true, true, true, true, false, RecordingAudioSupport.UnsupportedSampleRate)]
    public void EncoderControlsFollowOutputTrackAndAvailableFormat(RecordingOutput output, RecordingAudioCodec preferred,
        int channels, int sampleRate, bool video, bool audio, bool parameters, bool fallback, bool enabled,
        RecordingAudioSupport? unavailableReason)
    {
        var controls = new RecordingEncodingControls(output, preferred, channels, sampleRate);
        Assert.Equal(video, controls.ShowsVideoCodec);
        Assert.Equal(audio, controls.ShowsAudioCodec);
        Assert.Equal(parameters, controls.ShowsVideoParameters);
        Assert.Equal(fallback, controls.ShowsAudioFallback);
        Assert.Equal(enabled ? preferred : RecordingAudioCodec.Pcm, controls.SelectedAudio);
        Assert.Equal((enabled, unavailableReason), controls.AudioOption(preferred));
    }

    [Theory]
    [InlineData(RecordingOutput.Native, "EncodingNativeHint")]
    [InlineData(RecordingOutput.Ffv1, "EncodingLive")]
    [InlineData(RecordingOutput.ProRes422Lt, "EncodingLive")]
    [InlineData(RecordingOutput.ProRes422, "EncodingLive")]
    [InlineData(RecordingOutput.H264, "EncodingLive")]
    [InlineData(RecordingOutput.H265, "EncodingProgressiveHint")]
    [InlineData(RecordingOutput.Av1, "EncodingProgressiveHint")]
    [InlineData(RecordingOutput.Mpeg2, "EncodingMpeg2Mp4")]
    public void BothDesktopsUseTheNativeEncodingHint(RecordingOutput output, string hint) =>
        Assert.Equal(hint, new RecordingEncodingControls(output, RecordingAudioCodec.Pcm, 2, 48000).HintKey);

    [Theory]
    [InlineData(RecordingOutput.Native, null, 0, 16, null, 48000, null)]
    [InlineData(RecordingOutput.Ffv1, 8000, 8, 32, RecordingAudioCodec.Flac8, 48000, null)]
    [InlineData(RecordingOutput.H264, 0, 0, 16, null, 48000, null)]
    [InlineData(RecordingOutput.Av1, null, 0, 16, RecordingAudioCodec.Aac320, 48000, 1000000)]
    [InlineData(RecordingOutput.Mpeg2, null, 0, 16, null, 48000, 1500000)]
    [InlineData(RecordingOutput.H264, 8000, 2, 16, RecordingAudioCodec.Pcm, 0, 1192000)]
    [InlineData(RecordingOutput.H265, 8000, 16, 32, RecordingAudioCodec.Pcm, 44100, 3822400)]
    [InlineData(RecordingOutput.H265, 8000, 8, 24, RecordingAudioCodec.Flac8, 44100, 2058400)]
    [InlineData(RecordingOutput.H264, 8000, 8, 16, RecordingAudioCodec.Aac320, 48000, 1040000)]
    [InlineData(RecordingOutput.Mpeg2, 8000, 2, 32, RecordingAudioCodec.Mp2384, 44100, 1048000)]
    public void SoftwareEstimatesIncludeSelectedAudioAndThreePercentOverhead(RecordingOutput output, int? kbps,
        uint channels, uint bits, RecordingAudioCodec? codec, int sampleRate, int? bytesBeforeOverhead) =>
        Assert.Equal(bytesBeforeOverhead * 1.03, RecordingEncodingRules.EstimateSoftwareBytesPerSecond(
            output, kbps, channels, bits, codec, audioSampleRateHz: sampleRate));

    [Theory]
    [InlineData(RecordingOutput.ProRes422, 1920, 1080, 29.97, 147.0)]
    [InlineData(RecordingOutput.ProRes422Lt, 1920, 1080, 29.97, 102.0)]
    [InlineData(RecordingOutput.ProRes422, 720, 576, 25.0, 24.524524524524523)]
    [InlineData(RecordingOutput.ProRes422, 1, 1, 1.0, 18.0)]
    [InlineData(RecordingOutput.ProRes422Lt, -1, 0, -1.0, 18.0)]
    [InlineData(RecordingOutput.ProRes422Lt, 8000, 6000, 120.0, 1200.0)]
    public void ProResUsesPixelRateWithGeometryFallbacksAndClamps(RecordingOutput output, int width, int height,
        double fps, double expectedMbps)
    {
        var estimate = RecordingEncodingRules.EstimateSoftwareBytesPerSecond(output, 12345, 0, 16, null, width, height, fps);
        Assert.Equal(expectedMbps * 125_000 * 1.03, estimate!.Value, precision: 6);
    }
}
