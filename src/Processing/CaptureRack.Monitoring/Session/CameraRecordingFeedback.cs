namespace CaptureRack.Monitoring.Session;

public readonly record struct CameraRecordingFeedback(string? HintKey, string? ReportPath)
{
    public static CameraRecordingFeedback For(bool hasVideo, bool? supported, bool hasFolder, bool recording, string? reportPath)
    {
        if (recording) return default;
        string? hint = null;
        if (hasVideo && supported == false)
            hint = "DsRecordUnsupported";
        else if (hasVideo && !hasFolder)
            hint = "DsRecordChooseFolder";
        return new(hint, reportPath);
    }

    public async Task<bool> OpenReportAsync(Func<string, Task<bool>> open)
    {
        if (ReportPath == null) return false;
        try { return await open(ReportPath); }
        catch (Exception) { return false; }
    }
}
