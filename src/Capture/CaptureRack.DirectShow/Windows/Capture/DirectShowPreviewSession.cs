using CaptureRack.Audio;
using System.Threading.Channels;
using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.QualityControl;
using CaptureRack.Recording;

namespace CaptureRack.DirectShow.Windows.Capture;

internal delegate DirectShowCaptureResult DirectShowGraphRunner(DirectShowCaptureRequest request,
    Action<DirectShowFormat, DirectShowFormat?> formats, CaptureSampleHandler video, CaptureSampleHandler audio,
    CancellationToken stop, Action<Func<DirectShowControlChange?, DirectShowControl[]>> serviceControls, Action<string> trace);

internal sealed class DirectShowPreviewSession(PreviewFeed feed, DirectShowGraphRunner runGraph,
    Func<DirectShowSampleSession.RawFrame, int, int, Task<byte[]>> decodeJpeg)
{
    private readonly DirectShowSampleSession samples = new();
    internal long SkippedBeforeDecode => samples.SkippedBeforeDecode;
    private readonly Channel<ControlRequest> controlRequests = Channel.CreateUnbounded<ControlRequest>(
        new UnboundedChannelOptions { SingleReader = true });
    private string stage = "Open device";

    internal DirectShowRecording StartRecording(string path, (string?, string?) tools, string? device = null,
        Action<NativeContainerAttempt>? progress = null, RecordingEncoding? encoding = null) =>
        samples.StartRecording(path, tools, device, progress, encoding);

    internal void FinishRecording(DirectShowRecording target) => samples.FinishRecording(target);
    private readonly Lock monitorGate = new();
    private LocalAudioMonitor? monitor;
    private StereoMonitor? spectrum;
    private long decoded, decodeFailures;
    private bool audioEnabled;
    private double audioVolume = 0.8;
    private AudioMonitorRoute audioRoute = AudioMonitorRoute.Default;

    internal DirectShowFormat? NegotiatedVideo => samples.NegotiatedVideo;
    internal DirectShowFormat? NegotiatedAudio => samples.NegotiatedAudio;

    internal event Action EvidenceChanged
    {
        add => samples.EvidenceChanged += value;
        remove => samples.EvidenceChanged -= value;
    }

    internal DirectShowPreviewEvidence ReadPreviewEvidence() => samples.ReadPreviewEvidence();

    internal SpeakerPlaybackState SpeakerState => Volatile.Read(ref monitor)?.State ?? SpeakerPlaybackState.Off;
    internal long Received => samples.Received;
    internal long Decoded => Interlocked.Read(ref decoded);
    internal long Unreadable => samples.Unreadable + Interlocked.Read(ref decodeFailures);
    internal string DiagnosticStage => Volatile.Read(ref stage);
    internal StereoLevels? ReadAudioLevels()
    {
        StereoMonitor.AudioWindow? window;
        lock (monitorGate)
            window = spectrum?.ReadForDisplay();
        return window?.Analyze();
    }

    internal void SetAudioMonitor(bool enabled, double volume)
    {
        lock (monitorGate)
        {
            audioEnabled = enabled;
            audioVolume = volume;
            if (monitor is { } playback)
            {
                playback.Enabled = enabled;
                playback.Volume = volume;
            }
        }
    }

    internal void SetAudioMonitorRoute(AudioMonitorRoute route)
    {
        lock (monitorGate)
        {
            audioRoute = route;
            spectrum?.Route = route;
        }
    }

    internal async Task<DirectShowCaptureResult> RunAsync(DirectShowCaptureRequest request, CancellationToken stop)
    {
        var decoder = Task.Run(() => DecodeAsync(stop), CancellationToken.None);
        try
        {
            var result = await Task.Run(() => runGraph(request, samples.SetFormats, samples.ReceiveVideo, ReceiveAudio,
                stop, ServiceControls, step =>
                {
                    if (step != "Stop the DirectShow graph.")
                        Volatile.Write(ref stage, step);
                }), CancellationToken.None)
                .ConfigureAwait(false);
            samples.End(result.Error is { } error ? new IOException(error) : null);
            return result;
        }
        catch (Exception error)
        {
            samples.End(error);
            throw;
        }
        finally
        {
            controlRequests.Writer.TryComplete();
            while (controlRequests.Reader.TryRead(out var pendingControl))
                pendingControl.Completion.TrySetException(new InvalidOperationException("The DirectShow preview ended."));
            try { await decoder.ConfigureAwait(false); }
            finally
            {
                while (samples.Frames.TryRead(out var pending))
                    pending.Dispose();
                lock (monitorGate)
                {
                    monitor?.Dispose();
                    monitor = null;
                }
            }
        }
    }

    internal async Task<DirectShowControl[]> AccessCameraControlsAsync(DirectShowControlChange? change, CancellationToken cancellation)
    {
        var completion = new TaskCompletionSource<DirectShowControl[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!controlRequests.Writer.TryWrite(new(change, completion, cancellation)))
            throw new InvalidOperationException("The DirectShow preview ended.");
        return await completion.Task.WaitAsync(cancellation).ConfigureAwait(false);
    }

    private void ServiceControls(Func<DirectShowControlChange?, DirectShowControl[]> access)
    {
        if (!controlRequests.Reader.TryRead(out var request))
            return;
        if (request.Cancellation.IsCancellationRequested)
        {
            request.Completion.TrySetCanceled(request.Cancellation);
            return;
        }
        try { request.Completion.TrySetResult(access(request.Change)); }
        catch (Exception error) { request.Completion.TrySetException(error); }
    }

    private sealed record ControlRequest(DirectShowControlChange? Change, TaskCompletionSource<DirectShowControl[]> Completion,
        CancellationToken Cancellation);

    private bool ReceiveAudio(CaptureSample sample)
    {
        samples.ReceiveAudio(sample);
        var audio = NegotiatedAudio;
        if (!DirectShowPreviewAudio.Supports(audio))
            return true;
        if (audio?.SampleRate is not (> 0 and <= 384000) ||
            sample.Bytes.Length / audio.BlockAlign!.Value is not (> 0 and <= 65536))
            return true;
        lock (monitorGate)
        {
            var channels = Math.Clamp(audio.Channels!.Value, 1, AudioMonitorRoute.MaxSupportedChannels);
            if (spectrum is null || spectrum.Channels != channels)
            {
                spectrum = new StereoMonitor(CaptureAudioFormat.Pcm32, (uint)audio.SampleRate.Value,
                    (uint)(audio.ValidBitsPerSample is > 0 ? audio.ValidBitsPerSample.Value : audio.BitsPerSample!.Value),
                    channels: channels)
                {
                    Route = audioRoute
                };
            }
            var active = monitor;
            if (audioEnabled && active is null)
                monitor = active = new LocalAudioMonitor((uint)audio.SampleRate.Value) { Enabled = true, Volume = audioVolume };

            PackedPcm.Monitor(audio.Channels.Value, audio.BitsPerSample!.Value, audio.BlockAlign.Value,
                sample.Bytes, spectrum, active);
        }
        return true;
    }

    private async Task DecodeAsync(CancellationToken stop)
    {
        try
        {
            await foreach (var raw in samples.Frames.ReadAllAsync(stop).ConfigureAwait(false))
            {
                using (raw)
                {
                    if (stop.IsCancellationRequested)
                        break;
                    var video = NegotiatedVideo!;
                    var encoding = samples.Encoding!;
                    var picture = DirectShowPreviewVideo.Picture(video, encoding);
                    try
                    {
                        if (DirectShowPreviewVideo.IsJpeg(encoding))
                        {
                            var jpeg = await decodeJpeg(raw, picture.Width, picture.Height).ConfigureAwait(false);
                            picture.SubmitBgra(feed, jpeg);
                        }
                        else if (!picture.TrySubmitRaw(feed, raw.Buffer.AsSpan(0, raw.Length), video.ImageBytes, video.BitmapTopDown == false))
                        {
                            Interlocked.Increment(ref decodeFailures);
                            continue;
                        }
                        Interlocked.Increment(ref decoded);
                    }
                    catch (Exception ex) when (ex is ArgumentException or IOException or System.Runtime.InteropServices.COMException)
                    {
                        Interlocked.Increment(ref decodeFailures);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            while (samples.Frames.TryRead(out var pending))
                pending.Dispose();
        }
    }
}
