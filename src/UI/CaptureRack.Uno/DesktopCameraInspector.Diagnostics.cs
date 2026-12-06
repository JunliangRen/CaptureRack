using System.Text.Json;
using System.Text.Json.Serialization;
using CaptureRack.Audio;
using CaptureRack.Camera;
using CaptureRack.Core;
using CaptureRack.Monitoring.Session;
using CaptureRack.Studio;
using Microsoft.UI.Xaml;

namespace CaptureRack.Uno;

internal sealed partial class DesktopCameraInspector
{
    private static readonly JsonSerializerOptions DiagnosticJson = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly CameraFormatChecks<CameraFormatCheck> formatChecks = new();
    private bool showPreviewEvidence;
    private string? previewState;
    private sealed record PreviewPcm(CaptureAudioInfo Format, CameraPcmSampleEvidence FirstSample);
    private volatile PreviewPcm? observedPcm;
    private volatile CameraVideoFormat? observedFormat;
    private volatile CameraSampleEvidence? observedSample;

    private void ClearFormatChecks()
    {
        formatChecks.Clear();
        showPreviewEvidence = false;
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

    private void UpdateFormatDetails()
    {
        var view = Card.FormatDetails;
        bool idle = !disposed && operation == null && !IsCapturing;
        Card.VideoSourcePicker.IsEnabled = Card.AudioSourcePicker.IsEnabled = idle;
        Card.MicrophoneAccess.IsEnabled = idle;
        Card.EnableFormats(idle && selected != null);
        view.SetAvailability(Card.DevicePicker.SelectedItem is CameraInspectorDevice, selected != null, idle && HasPreview,
            !disposed && operation == null && !IsRecording && !IsStopping);
        if (selected == null) return;
        var latest = formatChecks.Latest;
        var sampled = formatChecks.Sample;
        var fmt = showPreviewEvidence ? observedFormat : latest?.Negotiated;
        var first = showPreviewEvidence ? observedSample : sampled?.Sample;
        string? DescribePcm(CaptureAudioInfo? info) => info == null ? null :
            view.DescribeAudio(info.Codec, info.SampleRateHz, info.Channels, info.BitDepth);
        var advertised = view.DescribeVideo(selected.Encoding, (int?)selected.Size?.Width, (int?)selected.Size?.Height,
            selected.Interval?.FramesPerSecond, "DsFieldUnknown");
        var negotiated = fmt == null ? (showPreviewEvidence ? PreviewFailure : latest?.Failure) :
            view.DescribeVideo(fmt.Encoding, (int)fmt.Size.Width, (int)fmt.Size.Height, fmt.Interval?.FramesPerSecond, ScanKey(fmt.Scan));
        var received = first == null ? (showPreviewEvidence ? PreviewFailure : sampled?.Failure) :
            $"{first.Bytes:N0} B · {StudioLabels.Get(ScanKey(first.Scan))}" + (first.Complete ? "" : " · " + StudioLabels.Get("CameraInspectionFailed"));
        var livePcm = observedPcm;
        var pcmFormat = DescribePcm(showPreviewEvidence ? livePcm?.Format : latest?.NegotiatedAudio);
        var audioSample = showPreviewEvidence ? livePcm?.FirstSample : sampled?.AudioSample;
        var pcmSample = audioSample is { } block ? $"{StudioLabels.Get("DsAudio")} · {block.Bytes:N0} B" : null;
        view.ShowEvidence(StudioCameraFormatDetails.JoinStreams(advertised, DescribePcm(pcmInput?.Format)),
            StudioCameraFormatDetails.JoinStreams(negotiated, showPreviewEvidence ? pcmFormat : pcmFormat ?? AudioProblem(latest?.AudioFailure)),
            StudioCameraFormatDetails.JoinStreams(received, StudioCameraFormatDetails.JoinStreams(pcmSample,
                AudioProblem(showPreviewEvidence ? pcmFailure?.Message : sampled?.AudioFailure))));
    }

    private static string? AudioProblem(string? error) =>
        error != null ? $"{StudioLabels.Get("DsAudio")} · {error}" : null;

    private async Task VerifyFormatAsync(bool sample)
    {
        if (disposed || IsCapturing || operation != null || selected is not { } mode ||
            Card.DevicePicker.SelectedItem is not CameraInspectorDevice device) return;
        using var pending = new CancellationTokenSource();
        operation = pending;
        var token = pending.Token;
        var audio = pcmInput;
        showPreviewEvidence = false;
        formatChecks.SetResult(sample, null);
        Card.BusyBar.Visibility = Visibility.Visible;
        Card.RefreshButton.IsEnabled = Card.DevicePicker.IsEnabled = false;
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            var result = await Task.Run(() => audio == null ? CameraFormatCheck.Run(device.Id, mode, sample, token) :
                CameraFormatCheck.Run(device.Id, mode, sample, audio, OperatingSystem.IsLinux() ? PulseAudioCapture.Run : null, token), token);
            token.ThrowIfCancellationRequested();
            if (mode != selected || audio?.Id != pcmInput?.Id || !Equals(device, Card.DevicePicker.SelectedItem)) return;
            formatChecks.SetResult(sample, result);
            propertyError = result.Failure ?? AudioProblem(result.AudioFailure);
            DisplayNotice();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(operation, pending))
            {
                operation = null;
                Card.BusyBar.Visibility = Visibility.Collapsed;
                Card.RefreshButton.IsEnabled = Card.DevicePicker.IsEnabled = true;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private CameraInput? reportedInput;
    private string? catalogFailure, formatDiscoveryFailure, routeFailure;

    private async Task CopyFormatDiagnosticsAsync()
    {
        if (!Card.FormatDetails.CopyDiagnosticsButton.IsEnabled || disposed || operation != null ||
            Card.DevicePicker.SelectedItem is not CameraInspectorDevice device) return;
        using var pending = new CancellationTokenSource();
        operation = pending;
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
            var preview = previewState == null ? null : new CameraReport(previewState, observedFormat, livePcm?.Format, ReceivedUnits,
                DecodedFrames, Interlocked.Read(ref unreadable), Redact(PreviewFailure), observedSample, inputSequence.Snapshot())
            { FirstAudioSample = livePcm?.FirstSample, AudioFailure = Redact(pcmFailure?.Message) };
            var token = pending.Token;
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
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception error)
        {
            propertyError = error.Message;
            DisplayNotice();
        }
        finally
        {
            if (ReferenceEquals(operation, pending))
            {
                operation = null;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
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
        public CameraPcmSampleEvidence? FirstAudioSample { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? AudioFailure { get; init; }

        // Keep the original Unix report keys available alongside the shared fields.
        public CameraVideoFormat? Format => NegotiatedVideo;
        public long Received => ReceivedFrames;
        public long Decoded => DecodedFrames;
    }
}
