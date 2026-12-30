using CaptureRack.QualityControl;
using CaptureRack.Recording;

namespace CaptureRack.Monitoring.Session;

public sealed record CameraClipResult(string? PublishedPath, string? ReportPath, string? PartialPath,
    string? ReportError, Exception? Error)
{
    // Read the report outcome only after the writer has finished the sidecar.
    public static async Task<CameraClipResult> ObserveAsync(CameraPacketRecording writer, RecordingEncoding encoding,
        Exception? firstError = null)
    {
        string? published = null;
        try { published = await writer.Completion.ConfigureAwait(false); }
        catch (Exception error) { firstError ??= error; }
        return Resolve(encoding, published, writer.PartialPath, writer.ReportError, firstError);
    }

    public static CameraClipResult Resolve(RecordingEncoding encoding, string? published, string? partial,
        string? reportError, Exception? error)
    {
        // A failed report write can leave a pre-existing report at the expected path.
        string? report = null;
        if (reportError == null && (published ?? partial) is { } media)
        {
            var path = encoding.IsSoftware
                ? media + (published == null ? ".checkpoint.json" : ".encoding.json")
                : NativeCaptureReport.PathFor(media);
            if (File.Exists(path)) report = path;
        }
        return new(published, report, File.Exists(partial) ? partial : null, reportError, error);
    }

    public string Detail(Func<string, string> localize)
    {
        if (Error != null)
            return PartialPath != null
                ? string.Format(localize("DsRecordPartial"), PartialPath, Error.Message)
                : string.Format(localize("DsRecordError"), Error.Message);

        return ReportError != null
            ? string.Format(localize("DsReportWriteFailed"), PublishedPath, ReportError)
            : string.Format(localize("DsRecordSaved"), PublishedPath);
    }
}
