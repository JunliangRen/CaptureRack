using System.Text.Json;

namespace CaptureRack.SignalCapture;

public enum RfClipStage { Opening, Recording, Finalizing, Verifying, Saved, Failed, Queued }

public sealed record RfClipEntry(Guid Id, string Path, RfClipStage Stage, bool IsIq, long InputSamples = 0,
    RfClipReport? Report = null, string? Error = null)
{
    public long? RampFileSamples { get; init; }
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public string Status => Stage switch
    {
        RfClipStage.Opening => "Opening recording",
        RfClipStage.Recording => "Recording",
        RfClipStage.Finalizing => "Finalizing recording",
        RfClipStage.Queued => "Recorded ramp queued for verification",
        RfClipStage.Verifying => "Checking recorded ramp",
        RfClipStage.Failed => Error ?? "Recording failed",
        _ => Report?.Summary ?? "Saved"
    };
}

// Accessed on the host's presentation context. Each observer continues independently after detach.
public sealed class RfClipHistory
{
    public RfClipEntry? Latest { get; private set; }
    public event Action<RfClipEntry>? Changed;

    public void ClearSelection() => Latest = null;

    public async Task ObserveAsync(RfReceiverClip clip, bool iq)
    {
        var entry = new RfClipEntry(Guid.NewGuid(), clip.Path, RfClipStage.Opening, iq);
        Latest = entry;
        Publish(entry);
        Exception? failure = null;
        RfRampCheck? check = null;
        try
        {
            await clip.Ready;
            Publish(entry with { Stage = RfClipStage.Recording });
            await clip.Detached.Task;
            Publish(entry with { Stage = RfClipStage.Finalizing, InputSamples = clip.InputSamples });
            check = await clip.WriterFinished.Task;
        }
        catch (Exception ex) { failure = ex; }
        if (check != null)
        {
            await ObserveCheckAsync(entry, check, clip.Completion, clip.OwnsMedia, clip.OwnsReport);
            return;
        }

        try { await clip.Completion; }
        catch (Exception ex) { failure = ex; }
        await FinishAsync(entry with { InputSamples = clip.InputSamples }, null, failure, clip.OwnsMedia, clip.OwnsReport);
    }

    // A finalized native ramp enters history at the queue, without creating a second recording row.
    internal Task ObserveRampAsync(RfRampCheck check)
    {
        var entry = new RfClipEntry(Guid.NewGuid(), check.File.FinalPath, RfClipStage.Queued, false);
        Latest = entry;
        return ObserveCheckAsync(entry, check, check.Result, ownsMedia: true, ownsReport: true);
    }

    private async Task ObserveCheckAsync(RfClipEntry entry, RfRampCheck check, Task completion, bool ownsMedia, bool ownsReport)
    {
        entry = entry with { InputSamples = check.File.Live.Samples, RampFileSamples = check.File.FileSamples };
        if (entry.Stage == RfClipStage.Queued || !check.Previous.IsCompleted)
            Publish(entry with { Stage = RfClipStage.Queued });
        await check.Previous;
        Publish(entry with { Stage = RfClipStage.Verifying });
        Exception? failure = null;
        try { await completion; }
        catch (Exception ex) { failure = ex; }
        await FinishAsync(entry, check, failure, ownsMedia, ownsReport);
    }

    private async Task FinishAsync(RfClipEntry entry, RfRampCheck? check, Exception? failure, bool ownsMedia, bool ownsReport)
    {
        var report = ownsMedia || ownsReport
            ? await Task.Run(() => RfClipReport.Read(entry.Path, entry.IsIq, check != null, check?.VerifiedSamples,
                failure, ownsMedia, ownsReport))
            : null;
        string failureStage = check == null ? "Recording failed" :
            check.VerifiedSamples.HasValue ? "Publication failed" : "Ramp verification failed";
        Publish(entry with
        {
            Stage = failure is null ? RfClipStage.Saved : RfClipStage.Failed,
            Path = report?.MediaPath ?? entry.Path,
            InputSamples = report?.InputSamples ?? entry.InputSamples,
            Report = report,
            Error = failure is null ? null : $"{failureStage}: {failure.Message}"
        });
    }

    private void Publish(RfClipEntry entry)
    {
        if (Latest?.Id == entry.Id) Latest = entry;
        Changed?.Invoke(entry);
    }
}

public sealed record RfClipReport(string? MediaPath, long? InputSamples, long? WrittenSamples, string Summary, string Details)
{
    public string? SourceReportPath { get; init; }

    private static readonly JsonSerializerOptions ReportJson = new() { WriteIndented = true };

    internal static RfClipReport Read(string path, bool iq, bool verifying, long? verifiedSamples, Exception? error, bool ownsMedia = true, bool ownsReport = true)
    {
        string? media = null;
        if (ownsMedia)
        {
            if (error != null && File.Exists(path + ".partial")) media = path + ".partial";
            else if (File.Exists(path)) media = path;
        }
        var details = new List<string> { media ?? "No media file found" };
        JsonElement? ReadSidecar(string file)
        {
            try
            {
                using var stream = File.OpenRead(file);
                using var doc = JsonDocument.Parse(stream);
                details.Add(file + Environment.NewLine + JsonSerializer.Serialize(doc.RootElement, ReportJson));
                return doc.RootElement.Clone();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                details.Add(file + Environment.NewLine + ex.Message);
                return null;
            }
        }

        string? sourceReport = ownsReport ? path + (iq ? ".json" : ".fifo.json") : null;
        var data = sourceReport is null ? null : ReadSidecar(sourceReport);
        long? input = Number(data, iq ? "ReceivedIqPairs" : "InputSamples");
        bool hifi = iq && Number(data, "OutputRateHz").HasValue;
        long? written = Number(data, hifi ? "WrittenRfSamples" : iq ? "WrittenIqPairs" : "WrittenSamples");
        string unit = iq ? "I/Q pairs" : "samples";
        string loss = iq ? "Device-side loss unavailable" : Fifo(data);
        string summary = hifi ? $"Input {Format(input)} I/Q pairs · written {Format(written)} RF samples · {loss}" :
            $"Input {Format(input)} · written {Format(written)} {unit} · {loss}";
        if (verifying)
        {
            if (error is null) ReadSidecar(path + ".ramp.json");
            summary += verifiedSamples.HasValue ? $" · ramp verified {Format(verifiedSamples)} samples" :
                error != null ? " · ramp verification failed" : " · ramp report unavailable";
        }
        if (error != null) details.Insert(0, error.Message);
        return new(media, input, written, summary, summary + Environment.NewLine + string.Join(Environment.NewLine + Environment.NewLine, details))
        {
            SourceReportPath = sourceReport
        };
    }

    private static string Format(long? value) => value?.ToString("N0") ?? "—";

    private static string Fifo(JsonElement? data)
    {
        if (Number(data, "ValidIntervals") is not > 0 || Number(data, "DroppedSamples") is not { } dropped)
            return "FIFO loss unavailable";
        bool limited = Number(data, "ReadFailures") > 0 || Number(data, "UnrecognizedReadings") > 0 ||
            Flag(data, "MissedIntervals") || Flag(data, "PollingDisabled") || Flag(data, "CounterSaturated");
        return $"FIFO observed {Format(dropped)} dropped samples" + (limited ? " (incomplete telemetry)" : "");
    }

    private static long? Number(JsonElement? data, string key) =>
        data is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var result) ? result : null;

    private static bool Flag(JsonElement? data, string key) =>
        data is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
}
