using System.Text.Json;
using System.Text.Json.Serialization;
using CaptureRack.Audio;
using CaptureRack.Camera;
using CaptureRack.Core;
using CaptureRack.Monitoring.Session;

namespace CaptureRack.Uno;

internal sealed partial class DesktopCameraInspector
{
    private static readonly JsonSerializerOptions DiagnosticJson = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly CameraFormatChecks<CameraFormatCheck> formatChecks = new();
    private string? previewState;
    private sealed record PreviewPcm(CaptureAudioInfo Format, CameraPcmSampleEvidence FirstSample);
    private volatile PreviewPcm? observedPcm;
    private volatile CameraVideoFormat? observedFormat;
    private volatile CameraSampleEvidence? observedSample;

    private void ClearFormatChecks()
    {
        formatChecks.Clear();
        previewState = null;
        observedPcm = null;
        observedFormat = null;
        observedSample = null;
    }

    private static string ScanKey(CameraScan scan) => scan switch
    {
        CameraScan.Progressive => "DsProgressive", CameraScan.TopFirst => "DsTopFirst",
        CameraScan.BottomFirst => "DsBottomFirst", _ => "DsFieldUnknown"
    };

    private bool CanInspectSelectedFormat => HasPreview || CameraFormatCheck.CanInspectPackets(selected);

    private void UpdateFormatDetails()
    {
        var view = Card.FormatDetails;
        var text = view.Descriptions;
        if (disposed) return;
        var previewSupported = HasPreview;
        Card.ApplyAvailability(Activity, Card.DevicePicker.SelectedItem is CameraInspectorDevice,
            new(selected != null, previewSupported, SupportsRecording, CanInspect: CanInspectSelectedFormat));
        if (selected == null) return;
        bool showPreviewEvidence = formatChecks.View != CameraEvidenceView.Manual;
        var latest = formatChecks.Latest;
        var sampled = formatChecks.Sample;
        var fmt = showPreviewEvidence ? observedFormat : latest?.Negotiated;
        var first = showPreviewEvidence ? observedSample : sampled?.Sample;
        string? DescribePcm(CaptureAudioInfo? info) => info == null ? null :
            text.DescribeAudio(info.Codec, info.SampleRateHz, info.Channels, info.BitDepth);
        var advertised = text.DescribeVideo(selected.Encoding, (int?)selected.Size?.Width, (int?)selected.Size?.Height,
            selected.Interval?.FramesPerSecond, "DsFieldUnknown");
        var negotiated = fmt == null ? (showPreviewEvidence ? PreviewFailure : latest?.Failure) :
            text.DescribeVideo(fmt.Encoding, (int)fmt.Size.Width, (int)fmt.Size.Height, fmt.Interval?.FramesPerSecond, ScanKey(fmt.Scan));
        var livePcm = observedPcm;
        var pcmFormat = DescribePcm(showPreviewEvidence ? livePcm?.Format : latest?.NegotiatedAudio);
        var audioSample = showPreviewEvidence ? livePcm?.FirstSample : sampled?.AudioSample;
        string? sampleText;
        if (!showPreviewEvidence && sampled?.VideoPackets is { } packets)
        {
            sampleText = text.DescribeInspection(packets.Samples, sampled.AudioPackets?.Samples, null,
                packets.First, ScanKey(first?.Scan ?? CameraScan.Unknown), first?.PictureComplete, sampled.AudioPackets?.First, audioSample?.Frames,
                sampled.InputVideoSequence, sampled.VideoOutputDrops);
            sampleText = CameraFormatText.JoinStreams(sampleText,
                CameraFormatText.JoinStreams(sampled.Failure, text.AudioProblem(sampled.AudioFailure)));
        }
        else
        {
            sampleText = text.DescribeSamples(first?.Bytes, ScanKey(first?.Scan ?? CameraScan.Unknown), first?.PictureComplete,
                audioSample?.Bytes, showPreviewEvidence ? PreviewFailure : sampled?.Failure,
                showPreviewEvidence ? pcmFailure?.Message : sampled?.AudioFailure);
        }
        view.ShowEvidence(CameraFormatText.JoinStreams(advertised, DescribePcm(pcmInput?.Format)),
            CameraFormatText.JoinStreams(negotiated, showPreviewEvidence ? pcmFormat : pcmFormat ?? text.AudioProblem(latest?.AudioFailure)),
            sampleText, formatChecks.View);
    }

    private async Task VerifyFormatAsync(bool sample)
    {
        if (disposed || !Activity.CanChangeSource || !CanInspectSelectedFormat || selected is not { } mode ||
            Card.DevicePicker.SelectedItem is not CameraInspectorDevice device) return;
        await queries.RunAsync(async token =>
        {
            var audio = pcmInput;
            formatChecks.BeginManualCheck();
            formatChecks.SetResult(sample, null);
            StateChanged?.Invoke(this, EventArgs.Empty);
            var result = await Task.Run(() => audio == null ? CameraFormatCheck.Run(device.Id, mode, sample, token) :
                CameraFormatCheck.Run(device.Id, mode, sample, audio, OperatingSystem.IsLinux() ? PulseAudioCapture.Run : null, token), token);
            token.ThrowIfCancellationRequested();
            if (mode != selected || audio?.Id != pcmInput?.Id || !Equals(device, Card.DevicePicker.SelectedItem)) return;
            formatChecks.SetResult(sample, result);
            propertyError = result.Failure ?? Card.FormatDetails.Descriptions.AudioProblem(result.AudioFailure);
            DisplayNotice();
        }, QueryFinished);
    }

    private CameraInput? reportedInput;
    private string? catalogFailure, formatDiscoveryFailure, routeFailure;

    private Task CopyFormatDiagnosticsAsync()
    {
        if (disposed || !Activity.CanReadDiagnostics ||
            Card.DevicePicker.SelectedItem is not CameraInspectorDevice device) return Task.CompletedTask;
        return queries.RunAsync(token => CopyFormatDiagnosticsAsync(device, token), QueryFinished);
    }

    private async Task CopyFormatDiagnosticsAsync(CameraInspectorDevice device, CancellationToken token)
    {
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            string? Redact(string? text) => CameraDiagnosticReport.RedactDevice(
                CameraDiagnosticReport.RedactDevice(text, device.Id, StringComparison.Ordinal), pcmInput?.Id ?? "", StringComparison.Ordinal);
            CameraFormatCheck? Check(CameraFormatCheck? check) => check == null ? null : check with
            {
                Failure = Redact(check.Failure),
                AudioFailure = Redact(check.AudioFailure)
            };
            var capturedAt = DateTimeOffset.Now;
            var mode = selected;
            var audio = pcmInput;
            var livePcm = observedPcm;
            var firstVideo = observedSample;
            var preview = previewState == null ? null : new CameraReport(previewState, observedFormat, livePcm?.Format, ReceivedUnits,
                DecodedFrames, Interlocked.Read(ref unreadable), Redact(PreviewFailure), firstVideo, inputSequence.Snapshot())
            {
                FirstAudioSample = livePcm?.FirstSample,
                FirstVideoPacket = firstVideo?.ToPacketInfo(),
                AudioFailure = Redact(pcmFailure?.Message)
            };
            var live = liveProperties;
            CameraProperty[]? controls = null;
            string? controlsFailure = null;
            if (IsCapturing && (OperatingSystem.IsMacOS() ? actual == null : live == null))
                controlsFailure = "Camera controls are unavailable on the active stream.";
            else
            {
                try { controls = await AccessPropertiesAsync(device.Id, live, null, token); }
                catch (Exception error) when (error is not OperationCanceledException) { controlsFailure = Redact(error.Message); }
            }
            token.ThrowIfCancellationRequested();
            if (mode != selected || audio?.Id != pcmInput?.Id) return;
            var report = new UnixCameraReport
            {
                Backend = OperatingSystem.IsMacOS() ? "AVFoundation" : "V4L2",
                CapturedAt = capturedAt,
                ApplicationVersion = typeof(DesktopCameraInspector).Assembly.GetName().Version?.ToString(),
                Device = device.Name,
                DeviceQueryFailure = Redact(catalogFailure),
                FormatDiscovery = new(probe?.Choices.Length, Redact(formatDiscoveryFailure)),
                InputRoute = reportedInput,
                InputRouteFailure = Redact(routeFailure),
                SelectedFormats = new(mode, audio?.Name),
                CameraControls = controls,
                CameraControlFailure = controlsFailure,
                Negotiation = Check(formatChecks.Negotiation),
                Sample = Check(formatChecks.Sample),
                Preview = preview
            };
            Card.FormatDetails.CopyReport(JsonSerializer.Serialize(report, DiagnosticJson));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            propertyError = error.Message;
            DisplayNotice();
        }
    }

    private sealed class UnixCameraReport : CameraDiagnosticReport
    {
        public string? InputRouteFailure { get; init; }
        public object? SelectedVideo => SelectedFormats.Video;
        public object? SelectedAudio => SelectedFormats.Audio;
    }

    private sealed record CameraReport(string State, CameraVideoFormat? NegotiatedVideo, CaptureAudioInfo? NegotiatedAudio,
        long ReceivedFrames, long DecodedFrames, long UnreadableFrames, string? Failure, CameraSampleEvidence? FirstSample,
        VideoSequenceStats? InputVideoSequence) : CameraPreviewDiagnostic<CameraVideoFormat, CaptureAudioInfo, string>(
            State, NegotiatedVideo, NegotiatedAudio, ReceivedFrames, DecodedFrames, UnreadableFrames, Failure)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? AudioFailure { get; init; }

        // Keep the original Unix report keys available alongside the shared fields.
        public CameraVideoFormat? Format => NegotiatedVideo;
        public long Received => ReceivedFrames;
        public long Decoded => DecodedFrames;
    }
}
