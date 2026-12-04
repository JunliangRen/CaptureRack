using System.Diagnostics;
using CaptureRack.Audio;
using CaptureRack.DeckLink.Capture;

namespace CaptureRack.DeckLink;

internal interface IDeckLinkStreamInput
{
    uint DetectedMode { get; }
    bool? SignalLocked { get; }
    int EnableVideoInput(uint mode, uint format, uint flags);
    int EnableAudioInput(uint rate, uint depth, uint channels);
    int SetCallback(CaptureCallback? callback);
    int StartStreams();
    int StopStreams();
    int DisableAudioInput();
    int DisableVideoInput();
}

public static partial class DeckLinkCapture
{
    private const uint Ntsc = 0x6E747363;
    private const uint FormatDetection = 1;

    internal static CaptureStats RunCapture(IDeckLinkStreamInput input, CaptureDevice info,
        uint? requestedMode, TimeSpan? duration, Action<VideoMode, CaptureStats> progress,
        PreviewFeed? preview, CapturePixelFormat format, string? recordingPath, CaptureAudioFormat audioFormat,
        PreviewRecorder? previewRecorder, SpeakerMonitor? localAudioMonitor, uint audioChannels, CancellationToken stop)
    {
        var modes = info.Modes;
        if (modes.Count == 0)
            throw new InvalidOperationException("No capture modes for the selected video format and input.");

        var detectedMode = input.DetectedMode;
        var mode = modes.FirstOrDefault(mode => mode.Id == (requestedMode ?? detectedMode));
        var useDetection = requestedMode is null && info.SupportsFormatDetection;

        if (requestedMode is not null && mode is null)
            throw new InvalidOperationException($"Mode '{FormatFourCc(requestedMode.Value)}' is unavailable for the current input.");
        if (mode is null && !useDetection)
            throw new InvalidOperationException("Input mode was not detected. Pass a mode code from the list command.");

        mode ??= modes.FirstOrDefault(mode => mode.Id == Ntsc) ?? modes[0];
        var detect = useDetection;
        while (true)
        {
            var stats = Capture(input, mode, duration, detect, progress, preview, format, recordingPath,
                audioFormat, previewRecorder, automaticMode: requestedMode is null, localAudioMonitor, audioChannels, stop);
            if (stats.Error is not null || stats.NextMode is not { } next || stop.IsCancellationRequested)
                return stats;

            mode = modes.FirstOrDefault(candidate => candidate.Id == next)
                ?? throw new InvalidOperationException($"Detected mode '{FormatFourCc(next)}' is unavailable in the selected pixel format.");
            // The live UI keeps tracking input changes. The duration-based probe runs its resolved mode.
            detect = useDetection && previewRecorder is not null;
        }
    }

    private static CaptureStats Capture(IDeckLinkStreamInput input, VideoMode mode, TimeSpan? duration,
        bool detect, Action<VideoMode, CaptureStats> progress, PreviewFeed? preview,
        CapturePixelFormat format, string? recordingPath, CaptureAudioFormat audioFormat,
        PreviewRecorder? previewRecorder, bool automaticMode, SpeakerMonitor? localAudioMonitor, uint audioChannels, CancellationToken stop)
    {
        var empty = new CaptureStats();
        var readAudio = previewRecorder?.ReadAudioFromUi != true;
        if (stop.IsCancellationRequested)
            return empty;

        var lumaScaleBits = format == CapturePixelFormat.V210 ? 10 : 8;
        Check(input.EnableVideoInput(mode.Id, (uint)format, detect ? FormatDetection : 0), "EnableVideoInput");
        try
        {
            var (inputAudioFormat, enabledChannels) = EnableAudioInputWithFallback(
                input, audioFormat, audioChannels, preferPcm32Preview: preview is not null && recordingPath is null);
            try
            {
                using var recording = recordingPath is null ? null : new MovRecording(recordingPath, mode, format, audioFormat, audioChannels: enabledChannels);
                var callback = new CaptureCallback(preview, format, audioFormat, mode, recording, automaticMode, localAudioMonitor, audioChannels: enabledChannels);
                if (inputAudioFormat != audioFormat)
                    callback.UseMonitoringAudioFormat(inputAudioFormat);
                Check(input.SetCallback(callback), "SetCallback");
                try
                {
                    Check(input.StartStreams(), "StartStreams");
                    try
                    {
                        previewRecorder?.Connect(callback);
                        var clock = Stopwatch.StartNew();
                        var nextReport = TimeSpan.Zero;
                        var nextLockPoll = TimeSpan.Zero;
                        var fieldInterval = mode.PreviewFieldInterval;
                        while (!stop.IsCancellationRequested)
                        {
                            recording?.CheckWriter();
                            preview?.ConvertLatest(lumaScaleBits, fieldInterval);
                            var elapsed = clock.Elapsed;
                            if (preview is not null && elapsed >= nextLockPoll)
                            {
                                if (callback.IsWaitingForVideoFrames() &&
                                    input.SignalLocked is { } locked)
                                    callback.ObserveHardwareLock(locked);
                                nextLockPoll = elapsed + TimeSpan.FromMilliseconds(50);
                            }
                            var report = elapsed >= nextReport;
                            var switchMode = detect && callback.TryBeginModeChange();
                            var snapshot = callback.Snapshot(report || switchMode, readAudio: readAudio);
                            if (report || switchMode)
                            {
                                progress(mode, snapshot);
                                nextReport = clock.Elapsed + TimeSpan.FromMilliseconds(250);
                            }
                            if (snapshot.Error is not null || switchMode)
                                break;

                            var interval = TimeSpan.FromMilliseconds(preview is null ? 250 :
                                mode.IsInterlaced && preview.DeinterlaceMode == PreviewDeinterlaceMode.BobWeave2x ? 4 : 16);
                            if (duration is { } limit)
                            {
                                var remaining = limit - clock.Elapsed;
                                if (remaining <= TimeSpan.Zero)
                                    break;
                                interval = remaining < interval ? remaining : interval;
                            }

                            if (preview is null)
                                stop.WaitHandle.WaitOne(interval);
                            else if (!stop.IsCancellationRequested)
                                preview.WaitForInput(interval);
                        }
                    }
                    finally
                    {
                        try
                        {
                            Check(input.StopStreams(), "StopStreams");
                        }
                        finally
                        {
                            previewRecorder?.Disconnect();
                        }
                    }
                }
                finally
                {
                    Check(input.SetCallback(null), "Clear callback");
                }

                var result = callback.Snapshot(publishMonitor: true, readAudio: readAudio);
                if (recording is not null)
                    result.Recording = recording.Finish();
                return result;
            }
            finally
            {
                Check(input.DisableAudioInput(), "DisableAudioInput");
            }
        }
        finally
        {
            Check(input.DisableVideoInput(), "DisableVideoInput");
        }
    }

    private static (CaptureAudioFormat Format, uint Channels) EnableAudioInputWithFallback(
        IDeckLinkStreamInput input, CaptureAudioFormat requestedFormat, uint requestedChannels, bool preferPcm32Preview)
    {
        var candidates = CaptureAudio.ChannelFallbackOrder(requestedChannels);
        var lastHr = 0;
        foreach (var ch in candidates)
        {
            if (preferPcm32Preview && requestedFormat == CaptureAudioFormat.Pcm16 &&
                input.EnableAudioInput(CaptureAudio.SampleRate, (uint)CaptureAudioFormat.Pcm32, ch) >= 0)
                return (CaptureAudioFormat.Pcm32, ch);

            lastHr = input.EnableAudioInput(CaptureAudio.SampleRate, (uint)requestedFormat, ch);
            if (lastHr >= 0)
                return (requestedFormat, ch);
        }

        Check(lastHr, "EnableAudioInput");
        return (requestedFormat, CaptureAudio.Channels);
    }
}
