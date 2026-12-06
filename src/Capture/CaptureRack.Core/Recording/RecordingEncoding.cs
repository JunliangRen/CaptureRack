using System.Globalization;
using System.Text.RegularExpressions;
using CaptureRack.Core;

namespace CaptureRack.Recording;

public enum RecordingOutput { Native, Ffv1, H264, H265, Av1, Mpeg2, ProRes422Lt, ProRes422 }

public enum RecordingAudioCodec { Pcm, Flac8, Aac320, Mp2384 }

public sealed record RecordingEncoding(RecordingOutput Output = RecordingOutput.Native, int? VideoKbps = null,
    string? Level = null, bool Deinterlace = false, RecordingAudioCodec? AudioCodec = null)
{
    public static IReadOnlyList<string> ContainerExtensions => ContainerExtensionsFor(false);

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> OutputExtensions => ContainerExtensionsFor(false, Output == RecordingOutput.Mpeg2);

    internal static string[] ContainerExtensionsFor(bool preferTransportStream, bool mpeg2 = false) => mpeg2
        ? [".mp4", ".mkv"]
        : preferTransportStream
        ? [".ts", ".mov", ".mp4", ".mkv"]
        : [".mov", ".mp4", ".mkv"];

    // FFmpeg's native Layer II encoder has a 481-sample analysis/synthesis delay.
    public const int Mp2DelaySamples = 481;

    public bool IsSoftware => Output != RecordingOutput.Native;

    public static bool HasVideoBitrate(RecordingOutput output) =>
        output is RecordingOutput.H264 or RecordingOutput.H265 or RecordingOutput.Av1 or RecordingOutput.Mpeg2;

    public static int DefaultVideoKbps(RecordingOutput output) => output == RecordingOutput.Mpeg2 ? 12000 : 8000;

    public static bool SupportsAudio(RecordingAudioCodec codec, int channels, int rate) =>
        RecordingEncodingRules.AudioSupport(codec, channels, rate) == RecordingAudioSupport.Supported;

    public bool UsesFlacAudio(int? audioChannels = null) =>
        IsSoftware && SupportsAudio(RecordingAudioCodec.Flac8, audioChannels ?? 2, 48000) &&
        (AudioCodec == RecordingAudioCodec.Flac8 || AudioCodec is null && Output == RecordingOutput.Ffv1);

    public string FileTag => FileTagForAudioChannels();

    public string FileTagForAudioChannels(int? audioChannels = null)
    {
        var video = Output switch
        {
            RecordingOutput.Ffv1 => "Encoded_FFV1",
            RecordingOutput.H264 => "Encoded_H264",
            RecordingOutput.H265 => "Encoded_H265",
            RecordingOutput.Av1 => "Encoded_AV1",
            RecordingOutput.Mpeg2 => "Encoded_MPEG2",
            RecordingOutput.ProRes422Lt => "Encoded_ProRes422LT",
            RecordingOutput.ProRes422 => "Encoded_ProRes422",
            _ => "Native"
        };
        if (!IsSoftware || audioChannels == 0) return video;
        if (UsesFlacAudio(audioChannels)) return video + "_FLAC8";
        if (AudioCodec == RecordingAudioCodec.Aac320) return video + "_AAC320";
        if (AudioCodec == RecordingAudioCodec.Mp2384) return video + "_MP2_384";
        return Output == RecordingOutput.Ffv1 ? video + "_PCM" : video;
    }

    internal string[] Arguments(uint? fieldOrder, int? audioBits, int? audioChannels = null, int audioRate = 48000, int? height = null)
    {
        if (VideoKbps is < RecordingEncodingRules.MinBitrateKbps or > RecordingEncodingRules.MaxBitrateKbps)
            throw new ArgumentException("Video bitrate must be between 1 and 1,000,000 kb/s.");
        if (Level is not null && !Regex.IsMatch(Level, @"\A(?:[0-9]{1,3}(?:\.[0-9])?|low|main|high|high1440)\z"))
            throw new ArgumentException("Enter a codec level such as 4.1, or main for MPEG-2.");

        var interlaced = fieldOrder is 1 or 6 && !AppliesDeinterlacing(fieldOrder);
        if (RecordingEncodingRules.RequiresProgressiveDeinterlaceWarning(Output, interlaced, Deinterlace))
            throw new NotSupportedException(Output == RecordingOutput.H265
                ? "H.265 requires progressive input in this profile. Enable software deinterlacing or choose a progressive capture mode."
                : "AV1 requires progressive input. Enable software deinterlacing or choose a progressive capture mode.");
        var parity = fieldOrder == 1 ? "tff" : "bff";
        List<string> args = [];
        if (AppliesDeinterlacing(fieldOrder))
            args.AddRange(["-vf", FfmpegTools.BobWeaver(fieldOrder == 1, false)]);
        var level = Level;
        switch (Output)
        {
            case RecordingOutput.Ffv1:
                args.AddRange(["-c:v", "ffv1", "-level:v", "3", "-slicecrc", "1", "-slices", "16", "-g", "1"]);
                break;
            case RecordingOutput.ProRes422Lt:
            case RecordingOutput.ProRes422:
                args.AddRange(["-c:v", "prores_ks", "-profile:v", Output == RecordingOutput.ProRes422Lt ? "1" : "2",
                    "-pix_fmt", "yuv422p10le"]);
                if (interlaced)
                    args.AddRange(["-vf", $"setfield={parity}", "-flags:v", "+ildct"]);
                break;
            case RecordingOutput.H264:
                // x264 needs an even number of chroma rows per field for 4:2:0.
                var pixelFormat = interlaced && height % 4 == 2 ? "yuv422p" : "yuv420p";
                args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-tune", "zerolatency", "-pix_fmt", pixelFormat]);
                if (interlaced)
                    args.AddRange(["-vf", $"setfield={parity}", "-flags", "+ilme+ildct", "-x264-params", $"{parity}=1"]);
                break;
            case RecordingOutput.H265:
                args.AddRange(["-c:v", "libx265", "-preset", "ultrafast", "-tune", "zerolatency", "-pix_fmt", "yuv420p"]);
                if (level is not null)
                    args.AddRange(["-x265-params", $"level-idc={level}"]);
                level = null;
                break;
            case RecordingOutput.Av1:
                args.AddRange(["-c:v", "libsvtav1", "-preset", "9", "-pix_fmt", "yuv420p",
                    "-svtav1-params", "pred-struct=1:rc=2"]);
                if (level is not null)
                {
                    if (!decimal.TryParse(level, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var av1Level))
                        throw new ArgumentException("Enter an AV1 level such as 4.0.");
                    level = ((int)(av1Level < 10 ? av1Level * 10 : av1Level)).ToString(CultureInfo.InvariantCulture);
                }
                break;
            case RecordingOutput.Mpeg2:
                args.AddRange(["-c:v", "mpeg2video", "-pix_fmt", "yuv420p", "-bf", "0"]);
                if (level is not null)
                {
                    if (level is not ("low" or "main" or "high1440" or "high" or "10" or "8" or "6" or "4"))
                        throw new ArgumentException("Choose an MPEG-2 level of low, main, high1440, or high.");
                    args.AddRange(["-profile:v", "main"]);
                }
                if (interlaced)
                    args.AddRange(["-vf", $"setfield={parity}", "-flags", "+ilme+ildct"]);
                break;
            default:
                throw new InvalidOperationException("Select a software video encoder.");
        }
        if (HasVideoBitrate(Output))
        {
            var rate = VideoKbps ?? DefaultVideoKbps(Output);
            var kbps = rate.ToString(CultureInfo.InvariantCulture) + "k";
            args.AddRange(["-b:v", kbps, "-g", "30"]);
            if (level is not null)
                args.AddRange(["-level:v", level]);
        }
        if (audioBits is { } bits)
        {
            // FLAC supports up to 8 channels; preserve >8-channel PCM losslessly via stream copy in Matroska.
            var useFlac = UsesFlacAudio(audioChannels);
            if (RecordingEncodingRules.LossyAudioKbps(AudioCodec) is { } audioKbps)
            {
                if (!SupportsAudio(AudioCodec.GetValueOrDefault(), audioChannels ?? 2, audioRate))
                    throw new NotSupportedException($"The selected audio profile does not support {audioChannels} channels at {audioRate} Hz.");
                if (AudioCodec == RecordingAudioCodec.Aac320)
                    args.AddRange(["-c:a", "aac", "-profile:a", "aac_low"]);
                else
                    args.AddRange(["-c:a", "mp2", "-af", $"apad=pad_len={Mp2DelaySamples}"]);
                args.AddRange(["-b:a", audioKbps.ToString(CultureInfo.InvariantCulture) + "k"]);
            }
            else
                args.AddRange(useFlac
                ? ["-c:a", "flac", "-compression_level:a", "8", "-bits_per_raw_sample:a", Math.Max(16, bits).ToString(CultureInfo.InvariantCulture)]
                : ["-c:a", "copy"]);
            if (useFlac && bits == 32)
                args.AddRange(["-strict:a", "experimental"]);
        }
        return [.. args];
    }

    internal bool AppliesDeinterlacing(uint? fieldOrder) =>
        Deinterlace && Output is not (RecordingOutput.Native or RecordingOutput.Ffv1) && fieldOrder is 1 or 6;
}
