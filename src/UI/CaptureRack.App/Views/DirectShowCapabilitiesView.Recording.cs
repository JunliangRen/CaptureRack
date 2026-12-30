using CaptureRack.Monitoring.Session;
using CaptureRack.DirectShow.Windows.Capture;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Windows.Storage;
using Windows.System;

namespace CaptureRack.App.Views;

public sealed partial class DirectShowCapabilitiesView
{
    public event Action<string, QcCaptureLog?>? RecordingPublished;

    private readonly CameraRecordingState recording = new();

    public bool IsRecording => liveSession.Recording is not null;
    public bool IsFinalizing => liveSession.IsFinalizing;
    public bool SupportsRecording => ActiveVideo is { } video && DirectShowRecording.Supports(video, ActiveAudio);
    public bool CanRecord => !queries.IsBusy && liveSession.CanRecord;
    public string? SavedPath => recording.SavedPath;
    public string? RecordingReportPath => recording.ReportPath;
    public string? RecordingReportError => recording.ReportError;
    public string? RecordingDetail => recording.Detail;

    public void SetRecordingTarget(Func<string> directory, Func<string> label,
        Func<RecordingEncoding> encoding, Func<RecordingEncoding> output)
    {
        recording.Target = new(directory, label, encoding, output);
        UpdateRecordingControls();
    }

    internal void UpdateRecordingControls()
    {
        UpdateCameraControlState();
        Details.CopyDiagnosticsButton.IsEnabled = Activity.CanReadDiagnostics;
        SourceCard.ShowRecordingFeedback(recording.Feedback(VideoFormat != null, SupportsRecording, Activity.Recording));
    }

    private Task FinishRecording()
    {
        var task = liveSession.StopRecordingAsync();
        recording.Finalizing(L);
        UpdateRecordingControls();
        StateChanged?.Invoke(this, EventArgs.Empty);
        return task;
    }

#if WINDOWS_CAPTURE
    private static Task<bool> OpenReportFileAsync(string path) => Task.Run(() =>
    {
        using var handler = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        return handler != null;
    });
#else
    private static async Task<bool> OpenReportFileAsync(string path) =>
        await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(path));
#endif

    public Task ToggleRecordingAsync()
    {
        if (IsRecording)
            return IsFinalizing ? liveSession.StopRecordingAsync() : FinishRecording();
        return RecordAsync();
    }

    private async Task RecordAsync()
    {
        if (!CanRecord || ActiveVideo is not { } video)
            return;

        var audio = ActiveAudio;
        try
        {
            var dispatcher = DispatcherQueue;
            var request = recording.Prepare(profile => ClipNaming(video, audio, profile),
                work => dispatcher.TryEnqueue(() => work()), L, () => StateChanged?.Invoke(this, EventArgs.Empty));
            if (request == null)
            {
                RenderEvidence();
                return;
            }
            await liveSession.RecordAsync(request.Path, QcReports.FindTools(), capabilities?.Device.Name,
                request.Encoding, request.Progress, () =>
            {
                recording.Started(request, L);
                UpdateRecordingControls();
                RenderEvidence();
            }, PresentClip);
        }
        catch (Exception error)
        {
            recording.Failed(error, L);
            RenderEvidence();
        }
    }

    private void PresentClip(CameraClipResult result)
    {
        recording.Present(result, L, RecordingPublished);
        RenderEvidence();
    }
}
