using System.Globalization;
using CaptureRack.QualityControl;

namespace CaptureRack.Uno;

internal sealed record UnoQcBanner(string Title, string Detail, QcSeverity Severity)
{
    private const string FieldFlagsSuffix = " decoded frames did not expose field flags.";
    public IReadOnlyList<string> Warnings { get; private init; } = [];

    internal static UnoQcBanner From(OfflineQcResult result, QcCaptureLog? capture = null)
    {
        var outcome = QcOutcome.From(result, capture);
        var title = TitleFor(outcome.TitleKey);
        if (result is not OfflineQcResult.Media media)
            return new(title, DetailFor(outcome.Detail.Key), outcome.Severity);

        var warnings = media.Report.Warnings.ToList();
        // Preserve engine diagnostics, including missing tracks and missing field flags.
        // A track can also exist but decode to zero samples, producing only an outcome warning.
        foreach (var warning in outcome.Warnings)
        {
            var message = warning.Key switch
            {
                "QcWarnNoVideo" when !warnings.Contains("The file has no video track.") => "No video frames were captured.",
                "QcWarnNoAudio" when !warnings.Contains("The file has no audio track.") => "No audio samples were captured.",
                "QcWarnFieldFlags" when !warnings.Any(text => ReportsFieldFlags(text, media.Report.VideoFramesWithoutFieldFlags))
                    => warning.Format(_ => "{0:N0}" + FieldFlagsSuffix, CultureInfo.CurrentCulture),
                _ => null
            };
            if (message is not null && !warnings.Contains(message))
                warnings.Add(message);
        }
        return new(title, media.Report.Summary, outcome.Severity) { Warnings = warnings };
    }

    private static bool ReportsFieldFlags(string diagnostic, long count)
    {
        if (!diagnostic.EndsWith(FieldFlagsSuffix, StringComparison.Ordinal))
            return false;
        var number = diagnostic[..^FieldFlagsSuffix.Length];
        // The worker and the UI can format the same count with different grouping characters.
        return number == count.ToString("N0", CultureInfo.CurrentCulture) ||
            number == count.ToString(CultureInfo.InvariantCulture) ||
            CultureInfo.GetCultures(CultureTypes.SpecificCultures).Any(culture => number == count.ToString("N0", culture));
    }

    private static string TitleFor(string key) => key switch
    {
        "QcPassed" => "QC passed",
        "QcCancelled" => "QC cancelled",
        "QcUnavailable" => "FFmpeg tools unavailable",
        "QcFailed" => "QC failed",
        "TsCheckFailed" => "TS structure check failed",
        "TsCheckWarnings" => "TS structure passed with warnings",
        "TsCheckPassed" => "TS structure passed",
        "DvCheckFailed" => "DV structure check failed",
        "DvCheckPassed" => "DV structure passed",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown QC title.")
    };

    private static string DetailFor(string key) => key switch
    {
        "QcCancelledDetail" => "Open the file again to restart the check.",
        "TsCheckFailedDetail" => "Review the packet errors or trailing bytes below.",
        "TsCheckWarningsDetail" => "Review the transport warnings below.",
        "TsCheckPassedDetail" => "No transport errors detected.",
        "DvCheckFailedDetail" => "Review the frame errors or trailing bytes below.",
        "DvCheckPassedDetail" => "No DV DIF framing errors detected.",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown QC detail.")
    };
}
