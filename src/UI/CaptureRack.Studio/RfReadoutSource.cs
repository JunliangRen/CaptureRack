using CaptureRack.App;
using CaptureRack.SignalCapture;
using VHSDecode.Preview;

namespace CaptureRack.Studio;

internal readonly record struct RfReadoutSource(int? OutputRate, int? InputRate, bool IsIq, bool HasFifo)
{
    internal static RfReadoutSource FromFile(RfPlaybackFile? file) =>
        new(file?.Rate, file?.Rate, file?.IsIq == true, false);

    internal static RfReadoutSource FromReceiver(RfRecording? receiver) =>
        new(receiver?.Rate, receiver?.HardwareRate, receiver?.Rtl != null,
            receiver?.Ddd is { VendorId: 0x1209, ProductId: 0x2347 });

    internal static bool SameInput(RfRecording previous, RfRecording? current) =>
        current != null && previous.Ddd == current.Ddd && previous.Rtl == current.Rtl &&
        previous.HardwareRate == current.HardwareRate && (previous.Rtl == null || previous.Frequency == current.Frequency);

    internal List<TelemetryMetric> Metrics(RfMeasurement? reading, bool recentlyClipped, PreviewLockStatus? locks,
        Func<string, string> label, IFormatProvider culture)
    {
        var metrics = RfMeterMetrics.Format(OutputRate, reading?.CountClips(), recentlyClipped, label, culture);
        if (HasFifo)
            metrics.Add(RfFifoMetrics.DroppedSamples(reading?.Fifo?.ObservedDroppedSamples,
                reading?.FifoDisabled == true || reading?.Fifo?.CoverageLimited == true, label("RfFifoLost"), culture));
        if (locks is { } status)
            metrics.Add(RfMeterMetrics.DecoderLock(status.HorizontalLocked, status.VerticalLocked, status.ColorLocked, status.AudioLocked, label));
        return metrics;
    }
}
