using System.Globalization;
using CaptureRack.Core;

namespace CaptureRack.Monitoring.Session;

/// <summary>Localized descriptions of the selected camera streams and the samples they delivered.</summary>
public sealed class CameraFormatText(Func<string, string> localize)
{
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(video))]
    public static string? JoinStreams(string? video, string? audio) =>
        video == null ? audio : audio == null ? video : video + "\n" + audio;

    private string DescribeVideoSample(int bytes, string scanKey, bool? complete) =>
        $"{bytes:N0} B · {localize(scanKey)}" + (complete == true ? "" : " · " + localize(complete == false ? "CameraInvalidVideoSample" : "CameraUnknownVideoSample"));

    public string DescribeInspection(long videoPackets, long? audioPackets, int? drops,
        CapturePacketInfo? video, string scan, bool? complete,
        CapturePacketInfo? audio, int? audioFrames,
        VideoSequenceStats? sequence = null, long? outputDrops = null)
    {
        var rows = new List<string> { string.Format(localize("CameraPacketCount"), localize("DsVideo"), videoPackets) };
        if (audioPackets.HasValue) rows.Add(string.Format(localize("CameraPacketCount"), localize("DsAudio"), audioPackets));
        rows.Add(string.Format(localize("DsDriverDrops"), drops?.ToString("N0") ?? localize("CameraNotReported")));
        if (sequence is { } numbers)
            rows.Add($"{localize("CameraSequenceGaps")} · {numbers.MissingFrames?.ToString("N0") ?? localize("CameraNotReported")}");
        if (outputDrops.HasValue)
            rows.Add($"{localize("CameraVideoOutputDrops")} · {outputDrops.Value:N0}");
        if (video != null)
            rows.Add(FirstPacket("DsVideo", DescribeVideoSample(video.Bytes, scan, complete), video));
        if (audio != null)
        {
            var detail = $"{audio.Bytes:N0} B";
            if (audioFrames.HasValue) detail += " · " + string.Format(localize("CameraPcmFrames"), audioFrames);
            rows.Add(FirstPacket("DsAudio", detail, audio));
        }
        return string.Join("\n", rows);
    }

    private string FirstPacket(string stream, string detail, CapturePacketInfo packet)
    {
        static string Time(TimeSpan? time) => time?.TotalMilliseconds.ToString("0.####", CultureInfo.CurrentCulture) ?? "—";
        return string.Format(localize("CameraFirstPacket"), localize(stream), detail, Time(packet.Start), Time(packet.End));
    }

    public string? DescribeSamples(int? videoBytes, string scanKey, bool? complete, int? audioBytes,
        string? videoFailure = null, string? audioFailure = null)
    {
        var video = videoBytes.HasValue ? DescribeVideoSample(videoBytes.Value, scanKey, complete) : videoFailure;
        var pcm = audioBytes.HasValue ? $"{localize("DsAudio")} · {audioBytes.Value:N0} B" : null;
        return JoinStreams(JoinStreams(video, pcm), AudioProblem(audioFailure));
    }

    public string? AudioProblem(string? error) => error == null ? null : $"{localize("DsAudio")} · {error}";

    public string DescribeAudio(string codec, int? rate, int? channels, int? bits) =>
        string.Format(localize("DsAudioDescription"), codec, rate, channels, bits);

    public string DescribeVideo(string encoding, int? width, int? height, double? fps, string scanKey) =>
        width == null ? encoding : $"{encoding} · {width} × {height} · {fps:0.###} fps · {localize(scanKey)}";
}
