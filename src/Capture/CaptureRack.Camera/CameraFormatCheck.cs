using System.Diagnostics;
using System.Text.Json.Serialization;
using CaptureRack.Audio;
using CaptureRack.Core;
using CaptureRack.Camera.MacOS;

[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(CaptureRack.Camera.CameraPcmSampleEvidence))]

namespace CaptureRack.Camera;

public sealed record CameraSampleEvidence(int Bytes, CameraScan Scan, TimeSpan? Start, TimeSpan? End,
    bool Discontinuity, [property: JsonIgnore] bool Complete)
{
    [JsonConstructor]
    private CameraSampleEvidence(int bytes, CameraScan scan, TimeSpan? start, TimeSpan? end,
        bool discontinuity, bool? pictureComplete) : this(bytes, scan, start, end, discontinuity, pictureComplete == true)
    {
        UnknownCompleteness = !pictureComplete.HasValue;
    }

    private bool UnknownCompleteness { get; }

    [JsonPropertyName("Complete")]
    public bool? PictureComplete => UnknownCompleteness ? null : Complete;

    public CapturePacketInfo ToPacketInfo() => new(Bytes, Start, End, Discontinuity);

    public static CameraSampleEvidence From(CameraVideoFormat format, CaptureSample sample, CameraScan scan, bool corrupt) =>
        From(format, sample, scan, corrupt, sample.Bytes.Length);

    internal static CameraSampleEvidence From(CameraVideoFormat format, CaptureSample sample, CameraScan scan, bool corrupt, int bytes) =>
        new(bytes, scan, sample.StartTime, sample.EndTime, sample.Discontinuity,
            pictureComplete: corrupt || bytes <= 0 ? false : format.UnknownLayout ? null : format.IsComplete(bytes));
}

// A metadata-only camera callback reports the buffer size without borrowing pixel memory.
internal delegate void CameraInspectionSample(CaptureSample sample, CameraScan scan, bool corrupt, int? bufferBytes = null);

public sealed record CameraFormatCheck(CameraVideoFormat? Negotiated, CameraSampleEvidence? Sample, string? Failure)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CaptureAudioInfo? NegotiatedAudio { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraPcmSampleEvidence? AudioSample { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AudioFailure { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CapturePacketStatistics? VideoPackets { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CapturePacketStatistics? AudioPackets { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CapturePacketInfo? FirstVideoPacket => VideoPackets?.First ?? Sample?.ToPacketInfo();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraPcmSampleEvidence? FirstAudioPacket => AudioSample;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VideoSequenceStats? InputVideoSequence { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? VideoOutputDrops { get; init; }

    public static bool SupportsPacketInspection(uint? subtype) =>
        (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) && subtype is > 0;

    public static bool CanInspectPackets(CameraInspectorMode? mode) =>
        SupportsPacketInspection(mode?.PixelCode) && (!OperatingSystem.IsMacOS() ||
        mode?.Size is { Width: > 0 and <= 8192, Height: > 0 and <= 8192 });

    private static void InspectVideo(string device, CameraInspectorMode mode, Action<CameraVideoFormat> format,
        CameraInspectionSample receive, Action dropped, long? origin, CancellationToken stop) =>
        CameraVideoStream.Run(device, mode, format, receive, dropped, origin, null, inspectPackets: true, stop);

    public static CameraFormatCheck Run(string device, CameraInspectorMode mode, bool sample, CancellationToken token) =>
        Inspect((format, receive, _, _, dropped, stop) => InspectVideo(device, mode, format, receive, dropped, null, stop),
            null, sample, TimeSpan.FromSeconds(5), token, reportsVideoOutputDrops: OperatingSystem.IsMacOS());

    public static CameraFormatCheck Run(string device, CameraInspectorMode mode, bool sample, PcmInputDevice audio,
        Action<PcmInputDevice, long, Action<CaptureSample>, CancellationToken>? linuxPcm, CancellationToken token) =>
        Inspect((format, receive, pcm, audioError, dropped, stop) =>
        {
            if (OperatingSystem.IsMacOS())
            {
                AvCameraStream.RunPackets(device, mode, format, receive, dropped, stop, audio, pcm, audioError, inspectPackets: true);
                return;
            }
            if (!OperatingSystem.IsLinux() || linuxPcm == null) throw new PlatformNotSupportedException();
            long origin = Stopwatch.GetTimestamp();
            RunLinuxInputs(videoStop => InspectVideo(device, mode, format, receive, dropped, origin, videoStop),
                audioStop => linuxPcm(audio, origin, pcm, audioStop), audioError, stop);
        }, audio, sample, TimeSpan.FromSeconds(5), token, reportsVideoOutputDrops: OperatingSystem.IsMacOS());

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

    internal delegate void InspectInputs(Action<CameraVideoFormat> format, CameraInspectionSample video,
        Action<CaptureSample> pcm, Action<Exception> audioError, Action dropped, CancellationToken stop);

    internal static CameraFormatCheck Inspect(Action<Action<CameraVideoFormat>, CameraInspectionSample, CancellationToken> stream,
        bool sample, TimeSpan timeout, CancellationToken token) =>
        Inspect((format, receive, _, _, _, stop) => stream(format, receive, stop), null, sample, timeout, token);

    internal static CameraFormatCheck Inspect(InspectInputs stream, PcmInputDevice? audio, bool sample,
        TimeSpan timeout, CancellationToken token, bool reportsVideoOutputDrops = false)
    {
        token.ThrowIfCancellationRequested();
        using var deadline = new CancellationTokenSource(timeout);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        var observationToken = stop.Token;
        CameraVideoFormat? format = null;
        CameraSampleEvidence? first = null;
        CaptureAudioInfo? negotiatedAudio = null;
        CameraPcmSampleEvidence? firstPcm = null;
        string? failure = null, audioFailure = null;
        int pending = audio == null ? 1 : 2;
        int videoDone = 0, audioDone = 0, observing = 0;
        long outputDrops = 0;
        var sequence = sample ? new VideoSequenceCounter() : null;
        var videoPackets = sample ? new CapturePacketCounter() : null;
        var audioPackets = sample && audio != null ? new CapturePacketCounter() : null;
        void BeginObservation()
        {
            if (sample && Interlocked.Exchange(ref observing, 1) == 0)
                deadline.CancelAfter(timeout < CapturePacketCounter.InspectionDuration ? timeout : CapturePacketCounter.InspectionDuration);
        }
        void Complete(ref int track)
        {
            if (Interlocked.Exchange(ref track, 1) == 0 && Interlocked.Decrement(ref pending) == 0 && !sample)
                stop.Cancel();
        }
        try
        {
            stream(value =>
            {
                if (observationToken.IsCancellationRequested || videoDone != 0) return;
                BeginObservation();
                format = value;
                if (!sample) Complete(ref videoDone);
            }, (packet, scan, corrupt, bufferBytes) =>
            {
                if (!sample || observationToken.IsCancellationRequested) return;
                if (format == null) throw new InvalidDataException("Received a camera sample before its format.");
                sequence!.Observe(packet.FrameSequence);
                videoPackets!.Receive(packet, bufferBytes);
                if (videoDone != 0) return;
                first = CameraSampleEvidence.From(format, packet, scan, corrupt, bufferBytes ?? packet.Bytes.Length);
                Complete(ref videoDone);
            }, packet =>
            {
                if (audio == null || observationToken.IsCancellationRequested) return;
                BeginObservation();
                audioPackets?.Receive(packet);
                // A source error can precede a real delivery within the sample window.
                if (sample ? firstPcm != null : audioDone != 0) return;
                var evidence = CameraPcmSampleEvidence.From(audio, packet);
                if (sample) firstPcm = evidence;
                if (evidence.Frames.HasValue) negotiatedAudio = audio.Format;
                else audioFailure ??= "Incomplete camera PCM sample.";
                Complete(ref audioDone);
            }, error =>
            {
                if (deadline.IsCancellationRequested || token.IsCancellationRequested) return;
                audioFailure ??= error.Message;
                Complete(ref audioDone);
            }, () =>
            {
                if (!sample || observationToken.IsCancellationRequested) return;
                BeginObservation();
                Interlocked.Increment(ref outputDrops);
            }, observationToken);
        }
        catch (OperationCanceledException) when (observationToken.IsCancellationRequested) { }
        catch (Exception error) { failure = error.Message; }
        token.ThrowIfCancellationRequested();
        string missing = deadline.IsCancellationRequested ? "Camera inspection timed out." : "Camera inspection ended before delivery.";
        if (videoDone == 0) failure ??= missing;
        if (first is { PictureComplete: false }) failure ??= "Incomplete camera sample.";
        if (audio != null && audioDone == 0) audioFailure ??= missing;
        return new(format, first, failure)
        {
            NegotiatedAudio = negotiatedAudio,
            AudioSample = firstPcm,
            AudioFailure = audioFailure,
            InputVideoSequence = sequence?.Snapshot(),
            VideoOutputDrops = sample && reportsVideoOutputDrops && (first != null || outputDrops > 0) ? outputDrops : null,
            VideoPackets = videoPackets?.Snapshot(),
            AudioPackets = audioPackets?.Snapshot()
        };
    }
}
