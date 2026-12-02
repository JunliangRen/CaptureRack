namespace CaptureRack.QualityControl;

public sealed record QcJsonExport(string InputPath, string Suffix, string Json)
{
    public string SuggestedFileName => Path.GetFileNameWithoutExtension(InputPath) + Suffix;
    public static QcJsonExport From(TsFileReport report) => new(report.InputPath, ".ts-qc.json", report.ToJson(indented: true));
    public static QcJsonExport From(DvFileReport report) => new(report.InputPath, ".dv-qc.json", report.ToJson());

    public async Task SaveAsync(string path, string sourceCollisionMessage)
    {
        var target = Path.GetFullPath(path);
        if (string.Equals(target, Path.GetFullPath(InputPath), StringComparison.OrdinalIgnoreCase) ||
            await QcRecordingPaths.CompareAsync(target, InputPath, InputPath).ConfigureAwait(false)
                is QcRecordingPathMatch.PublishedMedia or QcRecordingPathMatch.Unresolved)
            throw new IOException(sourceCollisionMessage);

        var temporary = Path.Combine(Path.GetDirectoryName(target)!, $".CaptureRack-{Guid.NewGuid():N}.json.tmp");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var writer = new StreamWriter(output))
                await writer.WriteAsync(Json);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
