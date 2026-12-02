using CaptureRack.App;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioNavigation : UserControl
{
    public StudioNavigation() => InitializeComponent();

    internal Button Capture => CaptureModeButton;
    internal Button QualityControl => QcModeButton;
    internal void ShowQualityBadge(bool running, TelemetrySeverity? severity)
    {
        string? brush = running ? "StudioInfoBrush" : severity switch
        {
            TelemetrySeverity.Danger => "StudioDangerBrush",
            TelemetrySeverity.Caution => "StudioCautionBrush",
            TelemetrySeverity.Normal => "StudioSignalLockBrush",
            _ => null
        };
        QcNavBadgeDot.Visibility = brush == null ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        if (brush != null) QcNavBadgeDot.Fill = StudioBrushes.Resolve(this, brush);
    }

    internal void SetLabels(string capture, string qualityControl)
    {
        CaptureModeLabel.Text = capture;
        QcModeLabel.Text = qualityControl;
    }

    internal void ShowBrand(bool visible) => TitleBarBrand.Visibility = visible
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    internal void SetActive(bool capture, bool qualityControl)
    {
        ApplySegmentState(this, Capture, capture);
        ApplySegmentState(this, QualityControl, qualityControl);
    }

    internal static void ApplySegmentState(Microsoft.UI.Xaml.FrameworkElement scope, Button button, bool active)
    {
        var bg = StudioBrushes.Resolve(scope, active ? "StudioSegmentActiveBrush" : "StudioSegmentInactiveBrush");
        var border = active ? StudioBrushes.Resolve(scope, "StudioHairlineBrush") : StudioBrushes.Transparent;
        var fg = active ? StudioBrushes.Resolve(scope, "StudioTextPrimaryBrush") : StudioBrushes.Resolve(scope, "StudioTextSecondaryBrush");
        var weight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        if (!ReferenceEquals(button.Background, bg)) button.Background = bg;
        if (!ReferenceEquals(button.BorderBrush, border)) button.BorderBrush = border;
        if (!ReferenceEquals(button.Foreground, fg)) button.Foreground = fg;
        if (button.FontWeight.Weight != weight.Weight) button.FontWeight = weight;
    }
}
