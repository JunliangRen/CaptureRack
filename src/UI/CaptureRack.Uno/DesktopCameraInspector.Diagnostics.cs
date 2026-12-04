using System.Text.Json;
using System.Text.Json.Serialization;
using CaptureRack.Camera;
using CaptureRack.Core;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;

namespace CaptureRack.Uno;

internal sealed partial class DesktopCameraInspector
{
    private static readonly JsonSerializerOptions DiagnosticJson = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private CameraFormatCheck? negotiationCheck, sampleCheck, latestCheck;
    private bool showPreviewEvidence;
    private string? previewState;
    private volatile CaptureAudioInfo? observedAudio;
    private volatile CameraVideoFormat? observedFormat;
    private volatile CameraSampleEvidence? observedSample;

    private void ClearFormatChecks()
    {
        negotiationCheck = sampleCheck = latestCheck = null;
        showPreviewEvidence = false;
        previewState = null;
        observedAudio = null;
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
        Card.VideoSourcePicker.IsEnabled = idle;
        view.SetAvailability(Card.DevicePicker.SelectedItem is CameraInspectorDevice, selected != null, idle && HasPreview,
            !disposed && operation == null && !IsRecording && !IsStopping);
        if (selected == null) return;
        var fmt = showPreviewEvidence ? observedFormat : latestCheck?.Negotiated;
        var first = showPreviewEvidence ? observedSample : sampleCheck?.Sample;
        view.ShowEvidence(view.DescribeVideo(selected.Encoding, (int?)selected.Size?.Width, (int?)selected.Size?.Height,
                selected.Interval?.FramesPerSecond, "DsFieldUnknown"),
            fmt == null ? (showPreviewEvidence ? PreviewFailure : latestCheck?.Failure) : view.DescribeVideo(fmt.Encoding, (int)fmt.Size.Width, (int)fmt.Size.Height,
                fmt.Interval?.FramesPerSecond, ScanKey(fmt.Scan)),
            first == null ? (showPreviewEvidence ? PreviewFailure : sampleCheck?.Failure) : $"{first.Bytes:N0} B · {StudioLabels.Get(ScanKey(first.Scan))}" +
                (first.Complete ? "" : " · " + StudioLabels.Get("CameraInspectionFailed")));
    }

    private async Task VerifyFormatAsync(bool sample)
    {
        if (disposed || IsCapturing || operation != null || selected is not { } mode ||
            Card.DevicePicker.SelectedItem is not CameraInspectorDevice device) return;
        using var pending = new CancellationTokenSource();
        operation = pending;
        var token = pending.Token;
        showPreviewEvidence = false;
        latestCheck = null;
        if (sample) sampleCheck = null;
        else negotiationCheck = null;
        Card.BusyBar.Visibility = Visibility.Visible;
        Card.EnableFormats(false);
        Card.RefreshButton.IsEnabled = Card.DevicePicker.IsEnabled = Card.MicrophoneAccess.IsEnabled = false;
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            var result = await Task.Run(() => CameraFormatCheck.Run(device.Id, mode, sample, token), token);
            token.ThrowIfCancellationRequested();
            if (mode != selected || !Equals(device, Card.DevicePicker.SelectedItem)) return;
            latestCheck = result;
            if (sample) sampleCheck = result;
            else negotiationCheck = result;
            propertyError = result.Failure;
            DisplayNotice();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(operation, pending))
            {
                operation = null;
                Card.BusyBar.Visibility = Visibility.Collapsed;
                Card.EnableFormats(selected != null);
                Card.RefreshButton.IsEnabled = Card.DevicePicker.IsEnabled = Card.MicrophoneAccess.IsEnabled = true;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void CopyFormatDiagnostics()
    {
        if (!Card.FormatDetails.CopyDiagnosticsButton.IsEnabled || Card.DevicePicker.SelectedItem is not CameraInspectorDevice device) return;
        try
        {
            string? Redact(string? text) => text?.Replace(device.Id, "[device]", StringComparison.Ordinal);
            CameraFormatCheck? Check(CameraFormatCheck? check) => check == null ? null : check with { Failure = Redact(check.Failure) };
            Card.FormatDetails.CopyReport(JsonSerializer.Serialize(new { ReportVersion = 1, Backend = OperatingSystem.IsMacOS() ? "AVFoundation" : "V4L2",
                CapturedAt = DateTimeOffset.Now, Device = device.Name, SelectedVideo = selected, SelectedAudio = pcmInput?.Name,
                Negotiation = Check(negotiationCheck), Sample = Check(sampleCheck),
                Preview = previewState == null ? null : new CameraReport(previewState, observedFormat, observedAudio, ReceivedUnits,
                    DecodedFrames, Interlocked.Read(ref unreadable), Redact(PreviewFailure), observedSample, inputSequence.Snapshot()) }, DiagnosticJson));
        }
        catch (Exception error)
        {
            propertyError = error.Message;
            DisplayNotice();
        }
    }

    private sealed record CameraReport(string State, CameraVideoFormat? NegotiatedVideo, CaptureAudioInfo? NegotiatedAudio,
        long ReceivedFrames, long DecodedFrames, long UnreadableFrames, string? Failure, CameraSampleEvidence? FirstSample,
        VideoSequenceStats? InputVideoSequence) : CameraPreviewDiagnostic<CameraVideoFormat, CaptureAudioInfo, string>(
            State, NegotiatedVideo, NegotiatedAudio, ReceivedFrames, DecodedFrames, UnreadableFrames, Failure)
    {
        // Keep the original Unix report keys available alongside the shared fields.
        public CameraVideoFormat? Format => NegotiatedVideo;
        public long Received => ReceivedFrames;
        public long Decoded => DecodedFrames;
    }
}
