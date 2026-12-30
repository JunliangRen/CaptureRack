using CaptureRack.QualityControl;
using CaptureRack.Recording;

namespace CaptureRack.Monitoring.Session;

public sealed record CameraRecordingTarget(Func<string> Directory, Func<string> Label,
    Func<RecordingEncoding> Encoding, Func<RecordingEncoding> PreviewEncoding);

public sealed record CameraRecordingRequest(string Path, RecordingEncoding Encoding, string ContainerOrder,
    Action<NativeContainerAttempt> Progress);

// Owned by the inspector's command context. Only Progress crosses to the writer.
public sealed class CameraRecordingState
{
    private readonly CameraRecordingProgress progress = new();
    public CameraRecordingTarget Target { get; set; } = new(() => "", () => "", () => new(), () => new());

    public string? SavedPath { get; private set; }
    public string? ReportPath { get; private set; }
    public string? ReportError { get; private set; }
    public string? Detail { get; private set; }

    public CameraRecordingFeedback Feedback(bool hasVideo, bool? supported, bool recording) =>
        CameraRecordingFeedback.For(hasVideo, supported, RecordingPaths.IsCameraOutputFolder(Target.Directory()), recording, ReportPath);

    public void Reset()
    {
        progress.End();
        SavedPath = ReportPath = ReportError = Detail = null;
    }

    public CameraRecordingRequest? Prepare(Func<RecordingEncoding, CameraClipNaming> naming,
        Action<Action> post, Func<string, string> localize, Action changed)
    {
        // Bad folder selections keep the previous clip accessible, but the new
        // failure must not be presented as a warning about the previous report.
        ReportError = null;
        var target = Target;
        var folder = RecordingPaths.PrepareCameraOutputFolder(target.Directory());
        if (folder == null)
        {
            Detail = localize("DsRecordChooseFolder");
            return null;
        }

        var reel = target.Label();
        var time = DateTime.Now;
        var profile = target.Encoding();
        var name = naming(profile);
        var path = name.AvailablePath(folder, reel, time);
        Reset();
        return new(path, profile, name.ContainerOrder, progress.Begin(post, localize, detail =>
        {
            Detail = detail;
            changed();
        }));
    }

    public void Started(CameraRecordingRequest request, Func<string, string> localize) =>
        Detail = string.Format(localize("DsRecordActive"), Path.ChangeExtension(request.Path, null), request.ContainerOrder);

    public void Finalizing(Func<string, string> localize) => Detail = localize("DsRecordFinalizing");

    public void Failed(Exception error, Func<string, string> localize)
    {
        progress.End();
        Detail = string.Format(localize("DsRecordError"), error.Message);
    }

    public void Present(CameraClipResult result, Func<string, string> localize, Action<string, QcCaptureLog?>? publish)
    {
        progress.End();
        SavedPath = result.PublishedPath;
        ReportPath = result.ReportPath;
        ReportError = result.ReportError;
        Detail = result.Detail(localize);
        // QC observes these fields synchronously, including on a close-time stop.
        if (SavedPath != null)
            publish?.Invoke(SavedPath, null);
    }

    public void InputFailed(Exception error)
    {
        // A late microphone failure may follow a saved clip whose report was
        // refused. Preserve both diagnostics even though no report can open.
        if (ReportError != null) AppendError(error);
        else if (ReportPath == null) Detail = error.Message;
    }

    public void AppendError(Exception error) => Detail += Environment.NewLine + error.Message;
}
