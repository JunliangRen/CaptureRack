namespace CaptureRack.Recording;

public enum SpaceWarning { None, Caution, Danger }

public readonly record struct RecordingCapacity
{
    private enum EstimateKind { FreeOnly, ChooseMode, WaitForMode, Variable, Duration, LowTime }

    private readonly ulong availableBytes;
    private readonly EstimateKind kind;
    private readonly double seconds;

    private RecordingCapacity(ulong availableBytes, EstimateKind kind, double seconds = 0) =>
        (this.availableBytes, this.kind, this.seconds) = (availableBytes, kind, seconds);

    public static RecordingCapacity FreeSpaceOnly(ulong availableBytes) => new(availableBytes, EstimateKind.FreeOnly);

    public static RecordingCapacity MissingVideoMode(ulong availableBytes, bool waitingForAutoMode) =>
        new(availableBytes, waitingForAutoMode ? EstimateKind.WaitForMode : EstimateKind.ChooseMode);

    public static RecordingCapacity ForSoftware(ulong availableBytes, double? bytesPerSecond) =>
        bytesPerSecond is > 0 ? AtRate(availableBytes, bytesPerSecond.Value) : new(availableBytes, EstimateKind.Variable);

    public static RecordingCapacity AtRate(ulong availableBytes, double bytesPerSecond) =>
        new(availableBytes, EstimateKind.Duration, availableBytes / bytesPerSecond);

    public static RecordingCapacity WithLowTimeWarning(ulong availableBytes, double remainingSeconds, double warningThresholdSeconds) =>
        new(availableBytes, remainingSeconds < warningThresholdSeconds ? EstimateKind.LowTime : EstimateKind.Duration, remainingSeconds);

    public (string Inspector, string Footer) Format(Func<string, string> localize, IFormatProvider culture)
    {
        var free = string.Format(culture, localize("StorageCapacity"), (availableBytes / (double)(1L << 30)).ToString("N1", culture));
        if (kind == EstimateKind.FreeOnly)
            return (free, free);

        var detail = kind switch
        {
            EstimateKind.ChooseMode => localize("StorageNeedsMode"),
            EstimateKind.WaitForMode => localize("StorageWaitingForAutoMode"),
            EstimateKind.Variable => localize("EncodingVariableBitrateNote"),
            _ => string.Format(culture, localize(kind == EstimateKind.LowTime ? "RfLowSpace" : "StorageDuration"),
                FormatDuration(seconds, localize, culture))
        };
        return ($"{free} · {detail}", kind is EstimateKind.ChooseMode or EstimateKind.WaitForMode ? free : detail);
    }

    public (double UsedPercent, SpaceWarning Warning)? MeasureVolume(ulong totalBytes)
    {
        if (totalBytes == 0)
            return null;

        var used = Math.Clamp((1.0 - (double)availableBytes / totalBytes) * 100.0, 0, 100);
        var free = 100.0 - used;
        var warning = kind == EstimateKind.LowTime || free < 5 ? SpaceWarning.Danger :
            free < 15 ? SpaceWarning.Caution : SpaceWarning.None;
        return (used, warning);
    }

    private static string FormatDuration(double seconds, Func<string, string> localize, IFormatProvider culture)
    {
        var minutes = (long)Math.Floor(seconds / 60);
        return minutes switch
        {
            < 1 => localize("UnderMinute"),
            < 60 => string.Format(culture, localize("Minutes"), minutes),
            _ => string.Format(culture, localize("HoursMinutes"), minutes / 60, minutes % 60)
        };
    }
}

public readonly record struct RecordingStorageDisplay(string Inspector, string Footer, string ToolTip,
    (double UsedPercent, SpaceWarning Warning)? Volume)
{
    public static RecordingStorageDisplay ForFolder(string folder, string? measuredFolder, RecordingCapacity? capacity,
        ulong totalBytes, Func<string, string> localize, IFormatProvider culture)
    {
        if (folder.Length == 0)
        {
            var choose = localize("ChooseStorage");
            return new(choose, choose, choose, null);
        }
        if (folder != measuredFolder || capacity == null)
        {
            var message = localize(folder != measuredFolder ? "StorageChecking" : "StorageUnavailable");
            return new(message, message, $"{folder}\n{message}", null);
        }
        var (inspector, footer) = capacity.Value.Format(localize, culture);
        return new(inspector, footer, $"{folder}\n{inspector}", capacity.Value.MeasureVolume(totalBytes));
    }
}
