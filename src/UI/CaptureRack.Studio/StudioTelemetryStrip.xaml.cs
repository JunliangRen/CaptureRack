using System.Collections.ObjectModel;
using System.ComponentModel;
using CaptureRack.App;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.Studio;

public sealed partial class StudioTelemetryStrip : UserControl
{
    private readonly ObservableCollection<TelemetryChipItem> telemetryItems = [];
    public StudioTelemetryStrip() => InitializeComponent();

    public void Show(IReadOnlyList<TelemetryMetric> metrics)
    {
        if (!ReferenceEquals(Chips.ItemsSource, telemetryItems))
            Chips.ItemsSource = telemetryItems;

        while (telemetryItems.Count > metrics.Count)
            telemetryItems.RemoveAt(telemetryItems.Count - 1);

        for (var i = 0; i < metrics.Count; i++)
        {
            var metric = metrics[i];
            var (bgKey, borderKey, fgKey) = metric.Severity switch
            {
                TelemetrySeverity.Danger => ("StudioDangerSoftBrush", "StudioDangerBrush", "StudioDangerBrush"),
                TelemetrySeverity.Caution => ("StudioCautionSoftBrush", "StudioCautionBrush", "StudioCautionBrush"),
                TelemetrySeverity.Info => ("StudioInfoSoftBrush", "StudioInfoBrush", "StudioInfoBrush"),
                _ => ("StudioCardBrush", "StudioHairlineBrush", "StudioTextPrimaryBrush")
            };
            var bg = StudioBrushes.Resolve(this, bgKey);
            var border = StudioBrushes.Resolve(this, borderKey);
            var fg = StudioBrushes.Resolve(this, fgKey);

            if (i < telemetryItems.Count)
                telemetryItems[i].Update(metric.Label, metric.Value, metric.Tooltip ?? "", bg, border, fg);
            else
                telemetryItems.Add(new TelemetryChipItem(metric.Label, metric.Value, metric.Tooltip ?? "", bg, border, fg));
        }
    }

    private sealed partial class TelemetryChipItem(string label, string value, string tooltip,
        Brush chipBackground, Brush chipBorder, Brush valueForeground) : INotifyPropertyChanged
    {
        public string Label { get; private set; } = label;
        public string Value { get; private set; } = value;
        public string Tooltip { get; private set; } = tooltip;
        public Brush ChipBackground { get; private set; } = chipBackground;
        public Brush ChipBorder { get; private set; } = chipBorder;
        public Brush ValueForeground { get; private set; } = valueForeground;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Update(string label, string value, string tooltip, Brush bg, Brush border, Brush fg)
        {
            if (Label != label) { Label = label; Notify(nameof(Label)); }
            if (Value != value) { Value = value; Notify(nameof(Value)); }
            if (Tooltip != tooltip) { Tooltip = tooltip; Notify(nameof(Tooltip)); }
            if (!ReferenceEquals(ChipBackground, bg)) { ChipBackground = bg; Notify(nameof(ChipBackground)); }
            if (!ReferenceEquals(ChipBorder, border)) { ChipBorder = border; Notify(nameof(ChipBorder)); }
            if (!ReferenceEquals(ValueForeground, fg)) { ValueForeground = fg; Notify(nameof(ValueForeground)); }
        }

        private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

}
