namespace CaptureRack.QualityControl;

public enum OfflineFileKind { Media, TransportStream, Dv }

public abstract record OfflineQcResult
{
    private OfflineQcResult() { }

    public abstract QcStatus Status { get; }

    public sealed record Media(QcResult Report) : OfflineQcResult
    {
        public override QcStatus Status => Report.Status;
    }

    public sealed record TransportStream(TsFileReport Report) : OfflineQcResult
    {
        public override QcStatus Status => Report.Success ? QcStatus.Passed : QcStatus.Failed;
    }

    public sealed record Dv(DvFileReport Report) : OfflineQcResult
    {
        public override QcStatus Status => Report.Success ? QcStatus.Passed : QcStatus.Failed;
    }

    public sealed record Cancelled : OfflineQcResult
    {
        public override QcStatus Status => QcStatus.Cancelled;
    }
}

public sealed class OfflineFileQc(string path)
{
    private static readonly (string Extension, OfflineFileKind Kind)[] Formats =
    [
        (".mov", OfflineFileKind.Media), (".mp4", OfflineFileKind.Media), (".mkv", OfflineFileKind.Media), (".mpg", OfflineFileKind.Media),
        (".ts", OfflineFileKind.TransportStream), (".ts192", OfflineFileKind.TransportStream),
        (".m2t", OfflineFileKind.TransportStream), (".dv", OfflineFileKind.Dv)
    ];

    public static IReadOnlyList<string> SupportedExtensions { get; } =
        Array.AsReadOnly(Formats.Select(format => format.Extension).ToArray());

    public static OfflineFileKind? Identify(string path)
    {
        var extension = Path.GetExtension(path);
        foreach (var format in Formats)
            if (string.Equals(format.Extension, extension, StringComparison.OrdinalIgnoreCase))
                return format.Kind;
        return null;
    }

    public OfflineFileKind Kind { get; } = Identify(path) ??
        throw new ArgumentException("Select a MOV, MP4, MKV, MPG, TS, TS192, M2T or DV file.", nameof(path));

    // Captured at publication, before a later clip can change the inspector.
    public string? RecordingReportError { get; init; }
    private readonly (string? Ffmpeg, string? Ffprobe)? mediaTools;
    internal OfflineFileQc(string path, (string? Ffmpeg, string? Ffprobe) mediaTools) : this(path) =>
        this.mediaTools = mediaTools;

    // Stage notifications return to the initiating context. Queued notifications expire when
    // this run completes or is cancelled, including when the caller immediately starts the next file.
    public Task<OfflineQcResult> RunAsync(QcCaptureLog? capture = null, Action<QcStage>? stageChanged = null,
        CancellationToken cancellation = default) => RunCoreAsync(capture, stageChanged, background: false, cancellation);

    /// <summary>Checks a finalized recording with background decoder limits even when no capture log is available.</summary>
    public Task<OfflineQcResult> RunAfterRecordingAsync(QcCaptureLog? capture = null, CancellationToken cancellation = default) =>
        RunCoreAsync(capture, null, background: true, cancellation);

    private async Task<OfflineQcResult> RunCoreAsync(QcCaptureLog? capture, Action<QcStage>? stageChanged,
        bool background, CancellationToken cancellation)
    {
        if (Kind == OfflineFileKind.Media)
        {
            var context = SynchronizationContext.Current;
            bool active = true;
            void Deliver(QcStage stage)
            {
                if (Volatile.Read(ref active) && !cancellation.IsCancellationRequested)
                    stageChanged?.Invoke(stage);
            }

            void ReportStage(QcStage stage)
            {
                if (context is null) Deliver(stage);
                else context.Post(_ => Deliver(stage), null);
            }

            try
            {
                // The media engine writes a cancellation report even if cancelled before its first stage.
                var result = await Task.Run(() => QcReports.RunWithToolsAsync(path, capture, null, mediaTools,
                    stageChanged is null ? null : ReportStage, cancellation, background, RecordingReportError), CancellationToken.None);
                return new OfflineQcResult.Media(result);
            }
            finally { Volatile.Write(ref active, false); }
        }

        try
        {
            if (Kind == OfflineFileKind.Dv)
                return new OfflineQcResult.Dv(await Task.Run(() => DvFile.Analyze(path, cancellation), cancellation));
            return new OfflineQcResult.TransportStream(await Task.Run(() => TsFile.Analyze(path, cancellation: cancellation), cancellation));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new OfflineQcResult.Cancelled();
        }
    }
}
