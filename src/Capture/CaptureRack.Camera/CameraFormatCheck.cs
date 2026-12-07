using System.Diagnostics;
using System.Text.Json.Serialization;
using CaptureRack.Audio;
using CaptureRack.Core;
using CaptureRack.Camera.Linux;
using CaptureRack.Camera.MacOS;

[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(CaptureRack.Camera.CameraPcmSampleEvidence))]

namespace CaptureRack.Camera;

public sealed record CameraSampleEvidence(int Bytes, CameraScan Scan, TimeSpan? Start, TimeSpan? End,
    bool Discontinuity, bool Complete)
{
    public static CameraSampleEvidence From(CameraVideoFormat format, CaptureSample sample, CameraScan scan, bool corrupt) =>
        new(sample.Bytes.Length, scan, sample.StartTime, sample.EndTime, sample.Discontinuity,
            !corrupt && format.IsComplete(sample.Bytes.Length));
}

public sealed record CameraFormatCheck(CameraVideoFormat? Negotiated, CameraSampleEvidence? Sample, string? Failure)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CaptureAudioInfo? NegotiatedAudio { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraPcmSampleEvidence? AudioSample { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AudioFailure { get; init; }

    // These compressed samples have a driver-reported payload length and no row stride.
    internal static string? PacketEncoding(uint? subtype, bool apple) => (apple, subtype) switch
    {
        (false, 0x34363248) or (true, 0x61766331) => "H264", // V4L2 H264 / Core Media avc1
        (false, 0x43564548) or (true, 0x68766331) => "HEVC", // HEVC / hvc1
        (false, 0x3247504d) or (true, 0x6d703276) => "MPEG2", // MPG2 / mp2v
        _ => null
    };

    public static bool SupportsPacketInspection(uint? subtype) =>
        (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) && PacketEncoding(subtype, OperatingSystem.IsMacOS()) != null;

    private static void InspectVideo(string device, CameraInspectorMode mode, Action<CameraVideoFormat> format,
        CameraVideoHandler receive, CancellationToken stop, long? origin = null)
    {
        if (OperatingSystem.IsMacOS())
        {
            AvCameraStream.Run(device, mode, format, receive, () => { }, stop, inspectPackets: true);
            return;
        }
        if (OperatingSystem.IsLinux() && PacketEncoding(mode.PixelCode, false) is { } encoding)
        {
            V4l2Stream.Run(device, mode.ToV4l2Mode(), actual =>
            {
                if (actual.FourCc != mode.PixelCode || actual.Planes.Count != 1)
                    throw new InvalidDataException("The camera did not negotiate the selected compressed stream.");
                format(new(actual.Size, encoding, actual.Interval, 0, CameraVideoStream.LinuxScan(actual.Field)));
            }, (packet, _, _, flags, field) => receive(packet, CameraVideoStream.LinuxScan(field), (flags & 0x40) != 0),
                stop, origin);
            return;
        }
        CameraVideoStream.Run(device, mode, format, receive, () => { }, stop, origin);
    }

    public static CameraFormatCheck Run(string device, CameraInspectorMode mode, bool sample, CancellationToken token) =>
        Inspect((format, receive, stop) => InspectVideo(device, mode, format, receive, stop),
            sample, TimeSpan.FromSeconds(5), token);

    public static CameraFormatCheck Run(string device, CameraInspectorMode mode, bool sample, PcmInputDevice audio,
        Action<PcmInputDevice, long, Action<CaptureSample>, CancellationToken>? linuxPcm, CancellationToken token) =>
        Inspect((format, receive, pcm, audioError, stop) =>
        {
            if (OperatingSystem.IsMacOS())
            {
                AvCameraStream.Run(device, mode, format, receive, () => { }, stop, audio, pcm, audioError, inspectPackets: true);
                return;
            }
            if (!OperatingSystem.IsLinux() || linuxPcm == null) throw new PlatformNotSupportedException();
            long origin = Stopwatch.GetTimestamp();
            RunLinuxInputs(videoStop => InspectVideo(device, mode, format, receive, videoStop, origin),
                audioStop => linuxPcm(audio, origin, pcm, audioStop), audioError, stop);
        }, audio, sample, TimeSpan.FromSeconds(5), token);

    internal static void RunLinuxInputs(Action<CancellationToken> video, Action<CancellationToken> pcm,
        Action<Exception> audioError, CancellationToken token)
    {
        using var audioStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var worker = Task.Run(() =>
        {
            try { pcm(audioStop.Token); }
            catch (OperationCanceledException) when (audioStop.IsCancellationRequested) { }
            catch (Exception error) { audioError(error); }
        }, CancellationToken.None); // Always join the reader, even when cancellation races startup.
        try { video(token); }
        finally
        {
            audioStop.Cancel();
            worker.GetAwaiter().GetResult();
        }
    }

    internal delegate void InspectInputs(Action<CameraVideoFormat> format, CameraVideoHandler video,
        Action<CaptureSample> pcm, Action<Exception> audioError, CancellationToken stop);

    internal static CameraFormatCheck Inspect(Action<Action<CameraVideoFormat>, CameraVideoHandler, CancellationToken> stream,
        bool sample, TimeSpan timeout, CancellationToken token) =>
        Inspect((format, receive, _, _, stop) => stream(format, receive, stop), null, sample, timeout, token);

    internal static CameraFormatCheck Inspect(InspectInputs stream, PcmInputDevice? audio, bool sample,
        TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var deadline = new CancellationTokenSource(timeout);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        CameraVideoFormat? format = null;
        CameraSampleEvidence? first = null;
        CaptureAudioInfo? negotiatedAudio = null;
        CameraPcmSampleEvidence? firstPcm = null;
        string? failure = null, audioFailure = null;
        int pending = audio == null ? 1 : 2;
        int videoDone = 0, audioDone = 0;
        void Complete(ref int track)
        {
            if (Interlocked.Exchange(ref track, 1) == 0 && Interlocked.Decrement(ref pending) == 0)
                stop.Cancel();
        }
        try
        {
            stream(value =>
            {
                if (stop.IsCancellationRequested || videoDone != 0) return;
                format = value;
                if (!sample) Complete(ref videoDone);
            }, (packet, scan, corrupt) =>
            {
                if (!sample || videoDone != 0 || stop.IsCancellationRequested) return;
                if (format == null) throw new InvalidDataException("Received a camera sample before its format.");
                first = CameraSampleEvidence.From(format, packet, scan, corrupt);
                Complete(ref videoDone);
            }, packet =>
            {
                if (audio == null || audioDone != 0 || stop.IsCancellationRequested) return;
                var evidence = CameraPcmSampleEvidence.From(audio, packet);
                if (sample) firstPcm = evidence;
                if (evidence.Frames.HasValue) negotiatedAudio = audio.Format;
                else audioFailure = "Incomplete camera PCM sample.";
                Complete(ref audioDone);
            }, error =>
            {
                if (deadline.IsCancellationRequested || token.IsCancellationRequested) return;
                audioFailure ??= error.Message;
                Complete(ref audioDone);
            }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) { failure = error.Message; }
        token.ThrowIfCancellationRequested();
        string missing = deadline.IsCancellationRequested ? "Camera inspection timed out." : "Camera inspection ended before delivery.";
        if (videoDone == 0) failure ??= missing;
        if (first is { Complete: false }) failure ??= "Incomplete camera sample.";
        if (audio != null && audioDone == 0) audioFailure ??= missing;
        return new(format, first, failure) { NegotiatedAudio = negotiatedAudio, AudioSample = firstPcm, AudioFailure = audioFailure };
    }
}
