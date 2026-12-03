using CaptureRack.Core;

namespace CaptureRack.Monitoring.Session;

public static class StudioAudioCaption
{
    public static string Format(CaptureAudioInfo audio, Func<string, string> label, IFormatProvider culture)
    {
        string LocalFormat(string key, params object[] values) => string.Format(culture, label(key), values);
        var depth = audio.BitDepth is { } bits ? LocalFormat("PreviewAudioBitDepth", bits) : LocalFormat("PreviewAudioBitDepth", "—");
        var rate = audio.SampleRateHz is { } hz ? LocalFormat("PreviewAudioSampleRate", (hz / 1000d).ToString("0.###", culture))
            : LocalFormat("PreviewAudioSampleRate", "—");
        var channels = LocalFormat("PreviewAudioChannels", audio.Channels?.ToString(culture) ?? "—");
        var bitrate = audio.BitRate is { } bps ? (audio.BitRateEstimated ? "≈" : "") + (bps / 1000d).ToString("N0", culture)
            : "—";
        return LocalFormat("PreviewAudioDetail", label("PreviewAudioHeading"), audio.Codec, depth, rate,
            channels, LocalFormat("PreviewAudioBitRate", bitrate));
    }
}
