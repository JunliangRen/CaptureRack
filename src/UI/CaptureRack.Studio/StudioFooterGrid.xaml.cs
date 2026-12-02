using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioFooterGrid : Grid
{
    public StudioFooterGrid() => InitializeComponent();

    internal void ArrangeTelemetry(FrameworkElement telemetry, bool compact)
    {
        FooterCenterColumn.Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        RowSpacing = compact ? 6 : 0;
        SetRow(telemetry, compact ? 1 : 0);
        SetColumn(telemetry, compact ? 0 : 1);
        SetColumnSpan(telemetry, compact ? 3 : 1);
        telemetry.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Center;
    }
}
