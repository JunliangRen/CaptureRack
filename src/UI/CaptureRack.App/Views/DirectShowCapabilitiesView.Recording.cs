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

    private Func<string> outputDirectory = () => "";
    private Func<string> recordingLabel = () => "";
    private Func<RecordingEncoding> recordingEncoding = () => new();
    private Func<RecordingEncoding> previewEncoding = () => new();
    private string? savedMediaPath, savedReportPath;
    private int recordGeneration;

    private string? recordingDetail;
    public bool IsRecording => liveSession.Recording is not null;
    public bool IsFinalizing => liveSession.IsFinalizing;
    public bool SupportsRecording => ActiveVideo is { } video && DirectShowRecording.Supports(video, ActiveAudio);
    public bool CanRecord => !queries.IsBusy && liveSession.CanRecord;
    public string? SavedPath => savedMediaPath;
    public string? RecordingReportPath => savedReportPath;
    public string? RecordingDetail => recordingDetail;

    public void SetRecordingTarget(Func<string> directory, Func<string> label,
        Func<RecordingEncoding> encoding, Func<RecordingEncoding> output)
    {
        outputDirectory = directory;
        recordingLabel = label;
        recordingEncoding = encoding;
        previewEncoding = output;
        UpdateRecordingControls();
    }

    internal void UpdateRecordingControls()
    {
        UpdateCameraControlState();
        Details.CopyDiagnosticsButton.IsEnabled = Activity.CanReadDiagnostics;
        var folder = outputDirectory();
        SourceCard.ShowRecordingFeedback(CameraRecordingFeedback.For(VideoFormat != null, SupportsRecording,
            RecordingPaths.IsCameraOutputFolder(folder), IsRecording, savedReportPath));
    }

    private Task FinishRecording()
    {
        var task = liveSession.StopRecordingAsync();
        recordingDetail = L("DsRecordFinalizing");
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
            var folder = RecordingPaths.PrepareCameraOutputFolder(outputDirectory());
            if (folder == null)
            {
                recordingDetail = L("DsRecordChooseFolder");
                RenderEvidence();
                return;
            }
            var label = recordingLabel();
            var time = DateTime.Now;
            var encoding = recordingEncoding();
            var naming = ClipNaming(video, audio, encoding);
            var path = naming.AvailablePath(folder, label, time);

            savedMediaPath = savedReportPath = null;
            var generation = ++recordGeneration;
            var dispatcher = DispatcherQueue;
            await liveSession.RecordAsync(path, QcReports.FindTools(), capabilities?.Device.Name, encoding, attempt =>
            {
                var key = attempt.Status switch
                {
                    NativeContainerStatus.Trying => "DsTryingContainer",
                    NativeContainerStatus.Verifying => "DsVerifyingContainer",
                    NativeContainerStatus.Selected when attempt.Container == "MKV" => "DsKeepingMkv",
                    _ => null
                };
                if (key is not null)
                    dispatcher.TryEnqueue(() =>
                    {
                        if (IsRecording && generation == recordGeneration)
                        {
                            recordingDetail = string.Format(L(key), attempt.Container);
                            StateChanged?.Invoke(this, EventArgs.Empty);
                        }
                    });
            }, () =>
            {
                recordingDetail = string.Format(L("DsRecordActive"), Path.ChangeExtension(path, null), naming.ContainerOrder);
                UpdateRecordingControls();
                RenderEvidence();
            }, PresentClip);
        }
        catch (Exception error)
        {
            recordingDetail = string.Format(L("DsRecordError"), error.Message);
            RenderEvidence();
        }
    }

    private void PresentClip(CameraClipResult result)
    {
        savedMediaPath = result.PublishedPath;
        savedReportPath = result.ReportPath;
        recordingDetail = result.Detail(L);
        if (result.PublishedPath is { } published)
            RecordingPublished?.Invoke(published, null);
        RenderEvidence();
    }
}
