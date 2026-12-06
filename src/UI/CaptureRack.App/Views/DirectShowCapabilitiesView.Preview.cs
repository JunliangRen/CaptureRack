using CaptureRack.Recording;
using CaptureRack.Audio;
using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.DirectShow.Windows.Capture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.App.Views;

public sealed partial class DirectShowCapabilitiesView
{
    private readonly DirectShowLiveSession liveSession = new(DirectShowJpegDecoder.DecodeAsync);
    private DirectShowFormat? VideoFormat => (VideoFormatPicker.SelectedItem as FormatOption)?.Format;
    private DirectShowFormat? AudioFormat => (AudioPicker.SelectedItem as FormatOption)?.Format;

    public event EventHandler? StateChanged;
    public bool IsCapturing => liveSession.IsCapturing;
    public bool IsStopping => liveSession.IsStopping;
    public bool CanStart => !liveSession.Closing && !queries.IsBusy && capabilities is not null && (HasPreview || SupportsRecording);
    public bool HasInput => ReceivedUnits > 0;
    public long ReceivedUnits => liveSession.Preview?.Received ?? 0;
    public long DecodedFrames => liveSession.Preview?.Decoded ?? 0;
    private DirectShowFormat? ActiveVideo => liveSession.Preview?.NegotiatedVideo ?? VideoFormat;
    private DirectShowFormat? ActiveAudio => liveSession.Preview is { NegotiatedVideo: not null } active ? active.NegotiatedAudio : AudioFormat;

    public int RecordingAudioRate => ActiveAudio?.SampleRate ?? 0;
    public int RecordingAudioChannels => ActiveAudio?.Channels ?? 0;
    internal int RecordingAudioBitsPerSample => ActiveAudio?.BitsPerSample ?? 16;
    public (int? Width, int? Height, double? FramesPerSecond) RecordingVideoGeometry =>
        (ActiveVideo?.Width, ActiveVideo?.Height, ActiveVideo?.FramesPerSecond);

    public double? EstimateSoftwareRate(RecordingEncoding encoding)
    {
        var (width, height, fps) = RecordingVideoGeometry;
        return RecordingEncodingRules.EstimateSoftwareBytesPerSecond(encoding.Output, encoding.VideoKbps,
            (uint)Math.Max(0, RecordingAudioChannels), RecordingAudioBitsPerSample > 16 ? 32u : 16u,
            encoding.AudioCodec, width, height, fps, RecordingAudioRate > 0 ? RecordingAudioRate : 48000);
    }

    public SpeakerPlaybackState SpeakerState => liveSession.Preview?.SpeakerState ?? SpeakerPlaybackState.Off;
    public bool HasPreview => ActiveVideo is { } video && DirectShowPreviewVideo.Encoding(video) is not null;
    public CaptureAudioInfo? AudioInfo => liveSession.Preview?.NegotiatedAudio?.DescribeAudio();
    public bool HasAudio => DirectShowPreviewAudio.Supports(ActiveAudio) && ActiveAudio?.SampleRate is > 0 and <= 384000;
    public bool HasDeinterlace => HasPreview && ActiveVideo is { FieldOrder: "top-first" or "bottom-first" } video &&
        !DirectShowPreviewVideo.IsJpeg(DirectShowPreviewVideo.Encoding(video)!);
    public string? PreviewFailure { get; private set; }
    public string? PreviewHint
    {
        get
        {
            var preview = liveSession.Preview;
            bool capturing = IsCapturing;
            return CameraTelemetry.PreviewHint(capturing, preview?.Decoded ?? 0, preview?.Unreadable ?? 0,
                capturing && VideoFormat?.IsMpeg2Video == true);
        }
    }

    public string? BuildFilenamePreview(string label)
    {
        if (ActiveVideo is not { } video)
            return null;
        if (previewEncoding() is { IsSoftware: true } encoding)
        {
            var sanitized = RecordingPaths.SanitizeLabel(label);
            var prefix = sanitized.Length == 0 ? "CaptureRack" : sanitized + "_CaptureRack";
            var tag = encoding.FileTagForAudioChannels(RecordingAudioChannels);
            return $"{prefix}_YYYYMMDD_HHmmss_DirectShow_{tag}{RecordingPaths.PreviewExtensions(CaptureRack.Recording.RecordingEncoding.ContainerExtensions)}";
        }
        var videoTag = video.IsMpeg2Video ? "MPEG2" : DirectShowPreviewVideo.Encoding(video) ?? "Video";
        var extensions = DirectShowRecording.OutputExtensions(video);
        return RecordingPaths.BuildDirectShowPreviewName(label, videoTag, ActiveAudio?.BitsPerSample, extensions);
    }

    public IReadOnlyList<TelemetryMetric> BuildLiveTelemetry(long previewSkippedFrames,
        Func<string, string> localize, IFormatProvider formatProvider) =>
        liveSession.Preview is { NegotiatedVideo: not null } source
            ? CameraTelemetry.BuildLiveTelemetry(source.Received, source.Decoded, source.Unreadable,
                source.SkippedBeforeDecode + previewSkippedFrames, localize, formatProvider, liveSession.RejectedPackets)
            : CameraTelemetry.IdleMetrics(localize);

    public void NotifyOutputFolderChanged() => UpdateRecordingControls();

    public void StopPreview()
    {
        if (!IsCapturing || IsStopping)
            return;
        if (IsRecording && !IsFinalizing)
            _ = FinishRecording();
        queries.Cancel();
        liveSession.StopPreview();
        RenderEvidence();
    }

    public Task StopForCloseAsync()
    {
        var stopping = IsCapturing && !IsStopping;
        var finalizing = stopping && IsRecording && !IsFinalizing;
        var completion = liveSession.StopForCloseAsync();
        if (stopping)
        {
            if (finalizing) recordingDetail = L("DsRecordFinalizing");
            queries.Cancel();
            RenderEvidence();
        }
        return completion;
    }

    public void SetAudioMonitor(bool enabled, double volume) => liveSession.Preview?.SetAudioMonitor(enabled, volume);

    public void SetAudioMonitorRoute(AudioMonitorRoute route) => liveSession.Preview?.SetAudioMonitorRoute(route);

    public StereoLevels? ReadAudioLevels() => liveSession.Preview?.ReadAudioLevels();

    private void UpdatePreviewControls()
    {
        PreviewUnavailableBanner.Visibility = VideoFormat is not null && !HasPreview && !SupportsRecording
            ? Visibility.Visible : Visibility.Collapsed;
        PreviewUnavailable.Text = L("DsPreviewUnsupported");
        UpdateRecordingControls();
    }

    public Task StartAsync(PreviewFeed feed)
    {
        if (CanStart && !IsCapturing && !IsRecording && capabilities?.Device is { } device && VideoFormat is { } video)
            return RunPreviewAsync(feed, device, video, AudioFormat);
        return Task.CompletedTask;
    }

    private Task RunPreviewAsync(PreviewFeed feed, DirectShowDevice device, DirectShowFormat video, DirectShowFormat? audio) =>
        liveSession.RunPreviewAsync(new(device.Id, video.Index, audio?.Index, TimeSpan.Zero)
        {
            InputRoute = capabilities?.CurrentInput,
            ExpectedVideo = video,
            ExpectedAudio = audio
        }, feed, () =>
        {
            var session = liveSession.Preview!;
            var dispatcher = DispatcherQueue;
            session.EvidenceChanged += () => dispatcher.TryEnqueue(() =>
            {
                if (liveSession.Preview == session && VideoFormat is { } selected)
                    ShowPreviewEvidence(selected);
            });
            formatChecks.BeginPreview();
            stoppedEvidence = default;
            previewDiagnostic = null;
            HideNotice();
            PreviewFailure = null;
            RenderEvidence();
        }, PreviewEnded);

    private void PreviewEnded(DirectShowPreviewSession session, DirectShowCaptureResult? report, Exception? failure)
    {
        stoppedEvidence = session.ReadPreviewEvidence();
        formatChecks.EndPreview();
        if (report is not null)
        {
            previewDiagnostic = SnapshotPreview(session, report.StopReason,
                report.Error is { } captureError ? DirectShowDiagnosticFailure.FromCaptureError(captureError) : null);
            PreviewFailure = report.Error;
        }
        else if (failure is not null)
        {
            previewDiagnostic = SnapshotPreview(session, "error",
                DirectShowDiagnosticFailure.FromException(session.DiagnosticStage, failure));
            PreviewFailure = failure.Message;
        }
        if (PreviewFailure is { } message)
            ShowNotice("PreviewFailed", InfoBarSeverity.Error, message);
        RenderEvidence();
    }
}
