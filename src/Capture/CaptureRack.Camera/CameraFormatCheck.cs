using System.Diagnostics;
using System.Text.Json.Serialization;
using CaptureRack.Audio;
using CaptureRack.Core;

namespace CaptureRack.Camera;

public sealed record CameraSampleEvidence(int Bytes, CameraScan Scan, TimeSpan? Start, TimeSpan? End,
    bool Discontinuity, bool Complete)
{
    public static CameraSampleEvidence From(CameraVideoFormat format, CaptureSample sample, CameraScan scan, bool corrupt) =>
        new(sample.Bytes.Length, scan, sample.StartTime, sample.EndTime, sample.Discontinuity,
            !corrupt && format.IsComplete(sample.Bytes.Length));
}

public sealed record CameraPcmSampleEvidence(int Bytes, int? Frames, TimeSpan? Start, TimeSpan? End, bool Discontinuity)
{
    public static CameraPcmSampleEvidence From(PcmInputDevice input, CaptureSample sample)
    {
        int align = input.Channels * (input.Bits / 8);
        int bytes = sample.Bytes.Length;
        int? frames = align > 0 && bytes > 0 && bytes % align == 0 ? bytes / align : null;
        return new(bytes, frames, sample.StartTime, sample.EndTime, sample.Discontinuity);
    }
}

public sealed record CameraFormatCheck(CameraVideoFormat? Negotiated, CameraSampleEvidence? Sample, string? Failure)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CaptureAudioInfo? NegotiatedAudio { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraPcmSampleEvidence? AudioSample { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AudioFailure { get; init; }

    public static CameraFormatCheck Run(string device, CameraInspectorMode mode, bool sample, CancellationToken token) =>
        Inspect((format, receive, stop) => CameraVideoStream.Run(device, mode, format, receive, () => { }, stop),
            sample, TimeSpan.FromSeconds(5), token);

    public static CameraFormatCheck Run(string device, CameraInspectorMode mode, bool sample, PcmInputDevice audio,
        Action<PcmInputDevice, long, Action<CaptureSample>, CancellationToken>? linuxPcm, CancellationToken token) =>
        Inspect((format, receive, pcm, audioError, stop) =>
        {
            if (OperatingSystem.IsMacOS())
            {
                CameraVideoStream.RunWithAudio(device, mode, format, receive, () => { }, stop, audio, pcm, audioError);
                return;
            }
            if (!OperatingSystem.IsLinux() || linuxPcm == null) throw new PlatformNotSupportedException();
            long origin = Stopwatch.GetTimestamp();
            RunLinuxInputs(videoStop => CameraVideoStream.Run(device, mode, format, receive, () => { }, videoStop, origin),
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
