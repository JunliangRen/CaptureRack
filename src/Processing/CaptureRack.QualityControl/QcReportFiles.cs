namespace CaptureRack.QualityControl;

public sealed class QcReportFiles(string mediaPath, QcResult? mediaReport)
{
    public string MediaPath { get; } = mediaPath;
    public string? CaptureLog => mediaReport?.CaptureLog;
    public string? FrameMd5 => mediaReport?.FrameMd5;
    public string? QcToolsReport => mediaReport?.QcToolsReport;
    public string? RfSourceReport { get; init; }
    public bool IgnoreRecordingReport { get; init; }
    public string RecordingReport => NativeCaptureReport.PathFor(MediaPath);

    public string RfFifoReport
    {
        get
        {
            var media = MediaPath.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
                ? MediaPath[..^".partial".Length] : MediaPath;
            return media + ".fifo.json";
        }
    }

    public string? ResolveArtifact(string tag) => tag switch
    {
        "video" => MediaPath,
        "log" => CaptureLog,
        "recording-report" => IgnoreRecordingReport ? null : RecordingReport,
        "rf-fifo" => RfFifoReport,
        "rf-source" => RfSourceReport,
        "hash" => FrameMd5,
        "report" => QcToolsReport,
        "folder" => Path.GetDirectoryName(MediaPath),
        _ => null
    };

    // Sidecars can appear after the history entry is created, particularly for queued RF checks.
    public bool HasRecordingReport => !IgnoreRecordingReport && File.Exists(RecordingReport);
    public bool HasRfFifoReport => File.Exists(RfFifoReport);
}
