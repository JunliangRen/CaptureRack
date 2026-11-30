namespace CaptureRack.QualityControl;

public sealed class QcReportFiles(string mediaPath, QcResult? mediaReport)
{
    public string MediaPath { get; } = mediaPath;
    public string? CaptureLog => mediaReport?.CaptureLog;
    public string? FrameMd5 => mediaReport?.FrameMd5;
    public string? QcToolsReport => mediaReport?.QcToolsReport;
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

    // Sidecars can appear after the history entry is created, particularly for queued RF checks.
    public bool HasRecordingReport => File.Exists(RecordingReport);
    public bool HasRfFifoReport => File.Exists(RfFifoReport);
}
