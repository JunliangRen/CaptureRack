using System.Globalization;

namespace CaptureRack.Recording;

public enum RecordingAudioSupport { Supported, UnsupportedChannels, UnsupportedSampleRate }

public readonly record struct RecordingEncodingControls(RecordingOutput Output, RecordingAudioCodec PreferredAudio,
    int Channels, int SampleRateHz)
{
    public string HintKey => Output switch
    {
        RecordingOutput.Native => "EncodingNativeHint",
        RecordingOutput.Mpeg2 => "EncodingMpeg2Mp4",
        RecordingOutput.Av1 or RecordingOutput.H265 => "EncodingProgressiveHint",
        _ => "EncodingLive"
    };
    public bool ShowsVideoCodec => Output != RecordingOutput.Native;
    public bool ShowsAudioCodec => ShowsVideoCodec && Channels > 0;
    public bool ShowsVideoParameters => RecordingEncoding.HasVideoBitrate(Output);
    public RecordingAudioCodec SelectedAudio => RecordingEncodingRules.SelectAudioCodec(PreferredAudio, Channels, SampleRateHz);
    public bool ShowsAudioFallback => ShowsAudioCodec && PreferredAudio != SelectedAudio;

    public (bool Enabled, RecordingAudioSupport? UnavailableReason) AudioOption(RecordingAudioCodec codec)
    {
        var support = RecordingEncodingRules.AudioSupport(codec, Channels, SampleRateHz);
        bool enabled = support == RecordingAudioSupport.Supported;
        // A missing track or unknown sample rate has no value to show in the option label.
        return (enabled, enabled || Channels == 0 || support == RecordingAudioSupport.UnsupportedSampleRate && SampleRateHz <= 0
            ? null : support);
    }
}

public static class RecordingEncodingRules
{
    public const int MinBitrateKbps = 1;
    public const int MaxBitrateKbps = 1_000_000;

    public static RecordingAudioSupport AudioSupport(RecordingAudioCodec codec, int channels, int sampleRateHz) => codec switch
    {
        RecordingAudioCodec.Flac8 when channels is < 1 or > 8 => RecordingAudioSupport.UnsupportedChannels,
        RecordingAudioCodec.Mp2384 when channels != 2 => RecordingAudioSupport.UnsupportedChannels,
        RecordingAudioCodec.Aac320 when channels is < 2 or > 8 => RecordingAudioSupport.UnsupportedChannels,
        RecordingAudioCodec.Mp2384 when sampleRateHz is not (32000 or 44100 or 48000) => RecordingAudioSupport.UnsupportedSampleRate,
        RecordingAudioCodec.Aac320 when sampleRateHz is not (32000 or 44100 or 48000 or 64000 or 88200 or 96000) => RecordingAudioSupport.UnsupportedSampleRate,
        _ => RecordingAudioSupport.Supported
    };

    public static RecordingAudioCodec RestoreAudioPreference(RecordingOutput output, RecordingAudioCodec? saved)
    {
        var codec = saved ?? (output is RecordingOutput.Native or RecordingOutput.Ffv1 ? RecordingAudioCodec.Flac8 : RecordingAudioCodec.Pcm);
        return Enum.IsDefined(codec) ? codec : RecordingAudioCodec.Pcm;
    }

    // The software editor survives a switch to native output. Its preferred audio may
    // differ from the codec the current input can supply.
    public static bool IsSoftwarePreference(RecordingEncoding? encoding) =>
        encoding is { IsSoftware: true } && Enum.IsDefined(encoding.Output) &&
        (encoding.VideoKbps is null or >= MinBitrateKbps and <= MaxBitrateKbps);

    public static RecordingEncoding RememberSoftware(RecordingEncoding previous, RecordingOutput output,
        RecordingAudioCodec preferredAudio, string? bitrateText, string? levelText, bool deinterlace)
    {
        var (valid, bitrate) = ValidateBitrateText(bitrateText);
        if (output == RecordingOutput.Native || !Enum.IsDefined(output)) return previous;
        // An invalid entry in the now-hidden rate box must not undo a switch to FFV1 or ProRes.
        if (!valid && RecordingEncoding.HasVideoBitrate(output)) return previous;
        return new(output, bitrate, levelText?.Trim(), deinterlace, preferredAudio);
    }

    public static RecordingAudioCodec SelectAudioCodec(RecordingAudioCodec preferred, int channels, int sampleRateHz) =>
        RecordingEncoding.SupportsAudio(preferred, channels, sampleRateHz) ? preferred : RecordingAudioCodec.Pcm;

    public static (RecordingEncoding Encoding, bool BitrateValid) ReadSelection(RecordingOutput output,
        RecordingAudioCodec preferredAudio, int channels, int sampleRateHz, string? bitrateText, string? levelText,
        bool deinterlace, bool savePreference = false)
    {
        var codec = savePreference ? preferredAudio : SelectAudioCodec(preferredAudio, channels, sampleRateHz);
        if (!RecordingEncoding.HasVideoBitrate(output))
            return (new(output, AudioCodec: codec), true);

        var (valid, bitrate) = ValidateBitrateText(bitrateText);
        var level = levelText?.Trim();
        return (new(output, bitrate, string.IsNullOrEmpty(level) ? null : level, deinterlace, codec), valid);
    }

    public static (bool IsValid, int? ParsedKbps) ValidateBitrateText(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return (true, null);

        return int.TryParse(rawText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var kbps) &&
            kbps is >= MinBitrateKbps and <= MaxBitrateKbps ? (true, kbps) : (false, null);
    }

    public static bool RequiresProgressiveDeinterlaceWarning(RecordingOutput output, bool? sourceIsInterlaced,
        bool softwareDeinterlaceEnabled) =>
        output is RecordingOutput.H265 or RecordingOutput.Av1 && sourceIsInterlaced == true && !softwareDeinterlaceEnabled;

    internal static int? LossyAudioKbps(RecordingAudioCodec? codec) => codec switch
    {
        RecordingAudioCodec.Aac320 => 320,
        RecordingAudioCodec.Mp2384 => 384,
        _ => null
    };

    public static double? EstimateSoftwareBytesPerSecond(RecordingOutput output, int? videoKbps, uint audioChannels,
        uint audioBitsPerSample, RecordingAudioCodec? audioCodec = null, int? width = null, int? height = null,
        double? framesPerSecond = null, int audioSampleRateHz = 48_000)
    {
        double videoBytesPerSecond;
        if (RecordingEncoding.HasVideoBitrate(output))
        {
            var kbps = videoKbps ?? RecordingEncoding.DefaultVideoKbps(output);
            if (kbps < MinBitrateKbps)
                return null;
            videoBytesPerSecond = kbps * 1000.0 / 8.0;
        }
        else if (output is RecordingOutput.ProRes422 or RecordingOutput.ProRes422Lt)
        {
            // Nominal ProRes data rates for 1920x1080 at 29.97 fps scale with pixel rate.
            var w = width is > 0 ? width.Value : 720;
            var h = height is > 0 ? height.Value : 486;
            var fps = framesPerSecond is > 0 ? framesPerSecond.Value : 29.97;
            var baseMbps = output == RecordingOutput.ProRes422 ? 147.0 : 102.0;
            var pixelRateRatio = (w * (double)h * fps) / (1920.0 * 1080.0 * 29.97);
            videoBytesPerSecond = Math.Clamp(baseMbps * pixelRateRatio, 18.0, 1200.0) * 1_000_000.0 / 8.0;
        }
        else
        {
            return null;
        }

        double audioBytesPerSecond = 0;
        if (audioChannels > 0)
        {
            var sampleRate = audioSampleRateHz > 0 ? audioSampleRateHz : 48_000;
            audioBytesPerSecond = LossyAudioKbps(audioCodec) is { } audioKbps
                ? audioKbps * 1000.0 / 8.0
                : sampleRate * (double)(int)(audioBitsPerSample / 8 * audioChannels);
        }
        return (videoBytesPerSecond + audioBytesPerSecond) * 1.03;
    }
}
