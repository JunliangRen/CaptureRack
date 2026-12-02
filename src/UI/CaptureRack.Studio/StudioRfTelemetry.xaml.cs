using CaptureRack.App;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfTelemetry : UserControl
{
    private double? lastFifoPercent;
    public StudioRfTelemetry()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => RefreshTheme();
        Loaded += (_, _) => RefreshTheme();
    }

    internal string Reading => TransportReading.Text;
    internal void ApplyLanguage(Func<string, string> labels) => TelemetrySectionHeading.Text = labels("RfTelemetryHeading");
    internal void RefreshTheme()
    {
        if (lastFifoPercent is { } percent) ApplyFifoBarTheme(percent);
    }

    public void SetTelemetry(string text, double? fifoUsedPercent = null)
    {
        lastFifoPercent = fifoUsedPercent;
        TransportReading.Text = text;
        var hasText = !string.IsNullOrWhiteSpace(text);
        var hasFifo = fifoUsedPercent.HasValue;
        TelemetryCard.Visibility = hasText || hasFifo ? Visibility.Visible : Visibility.Collapsed;
        FifoProgressBar.Visibility = FifoPercentText.Visibility = hasFifo ? Visibility.Visible : Visibility.Collapsed;
        if (fifoUsedPercent is { } pct)
        {
            var clamped = Math.Clamp(pct, 0, 100);
            FifoProgressBar.Value = clamped;
            FifoPercentText.Text = $"{clamped:F1}%";
            ApplyFifoBarTheme(clamped);
        }
    }

    private void ApplyFifoBarTheme(double percent)
    {
        var brushKey = percent >= 85
            ? "StudioDangerBrush"
            : percent >= 60
                ? "StudioCautionBrush"
                : "StudioAccentBrush";
        var brush = StudioBrushes.Resolve(this, brushKey);
        FifoProgressBar.Foreground = brush;
        FifoPercentText.Foreground = percent >= 60 ? brush : StudioBrushes.Resolve(this, "StudioTextSecondaryBrush");
    }
}
