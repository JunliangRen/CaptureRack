using System.Globalization;
using CaptureRack.SignalCapture;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.App.Controls;

public sealed partial class RfPeakMeter : UserControl
{
    private static readonly SolidColorBrush WhiteBrush = new(Colors.White);

    private readonly RfPeakBallistics ballistics = new();
    private Func<string, string> localize = key => key;
    private CultureInfo culture = CultureInfo.InvariantCulture;
    private double lastHigh = double.NaN;
    private double lastLow = double.NaN;
    private double lastHoldHigh = double.NaN;
    private double lastHoldLow = double.NaN;
    private double lastHoldHeight = double.NaN;

    public RfPeakMeter()
    {
        InitializeComponent();
        Reset();
    }

    public void ApplyLanguage(Func<string, string> localizer, CultureInfo currentCulture)
    {
        localize = localizer;
        culture = currentCulture;
        ToolTipService.SetToolTip(Channel, localize("RfLevelMeterHint"));
        RefreshClipBadges();
    }

    public void RefreshTheme() => RefreshClipBadges();

    public void Reset()
    {
        ballistics.Reset();
        lastHigh = lastLow = lastHoldHigh = lastHoldLow = double.NaN;
        ApplyTransforms();
        RefreshClipBadges();
    }

    public void Show(string channel, RfLevels levels, int scale, bool applyTransforms = true)
    {
        if (Channel.Text != channel) Channel.Text = channel;
        long previousPositive = ballistics.VisiblePositiveClips;
        long previousNegative = ballistics.VisibleNegativeClips;
        var (newPos, newNeg) = ballistics.UpdateInput(
            levels.Min, levels.Max, scale, levels.PositiveClips, levels.NegativeClips, levels.PositiveShortPeak, levels.NegativeShortPeak);
        if (applyTransforms)
            ApplyTransforms();
        if (previousPositive != ballistics.VisiblePositiveClips || previousNegative != ballistics.VisibleNegativeClips)
            RefreshClipBadges();
        if (newPos && previousPositive == 0)
            Pulse(High);
        if (newNeg && previousNegative == 0)
            Pulse(Low);
    }

    partial void Pulse(UIElement indicator);

    public void StepBallistics()
    {
        ballistics.StepFrame();
        ApplyTransforms();
    }

    private void ApplyTransforms()
    {
        var high = ballistics.PositiveNormalized * 100.0;
        var low = ballistics.NegativeNormalized * 100.0;
        var holdHigh = ballistics.PositivePeakHold * 100.0;
        var holdLow = ballistics.NegativePeakHold * 100.0;
        var holdHeight = HoldLow.Height;

        if (!(Math.Abs(high - lastHigh) < 0.02))
        {
            lastHigh = high;
            PositiveClip.Rect = new Windows.Foundation.Rect(0, 100 - high, 20, high);
        }
        if (!(Math.Abs(low - lastLow) < 0.02))
        {
            lastLow = low;
            NegativeClip.Rect = new Windows.Foundation.Rect(0, 0, 20, low);
        }
        if (!(Math.Abs(holdHigh - lastHoldHigh) < 0.02))
        {
            lastHoldHigh = holdHigh;
            var opacity = holdHigh > 0.5 ? 0.94 : 0;
            if (Math.Abs(HoldHigh.Opacity - opacity) > 1e-6) HoldHigh.Opacity = opacity;
            Canvas.SetTop(HoldHigh, 100 - holdHigh);
        }
        if (!(Math.Abs(holdLow - lastHoldLow) < 0.02) || !(Math.Abs(holdHeight - lastHoldHeight) < 0.01))
        {
            lastHoldLow = holdLow;
            lastHoldHeight = holdHeight;
            var opacity = holdLow > 0.5 ? 0.94 : 0;
            if (Math.Abs(HoldLow.Opacity - opacity) > 1e-6) HoldLow.Opacity = opacity;
            Canvas.SetTop(HoldLow, 100 + holdLow - holdHeight);
        }
    }

    private void MeterViewbox_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height <= 0) return;
        // Keep the cap two DIPs thick regardless of the vertical scale of the meter.
        HoldHigh.Height = HoldLow.Height = Math.Min(100, 400 / e.NewSize.Height);
        ApplyTransforms();
    }

    private void RefreshClipBadges()
    {
        var dangerBrush = StudioBrushes.Resolve(this, "StudioDangerBrush");
        var trackBrush = StudioBrushes.Resolve(this, "StudioMeterTrackBrush");
        var hairlineBrush = StudioBrushes.Resolve(this, "StudioHairlineBrush");
        var secondaryBrush = StudioBrushes.Resolve(this, "StudioTextSecondaryBrush");

        var posClips = ballistics.VisiblePositiveClips;
        if (posClips > 0)
        {
            High.Background = dangerBrush;
            High.BorderBrush = dangerBrush;
            HighLabel.Foreground = WhiteBrush;
            var tip = string.Format(culture, localize("RfClipPositiveTooltip"), posClips);
            ToolTipService.SetToolTip(High, tip);
            AutomationProperties.SetName(High, tip);
        }
        else
        {
            High.Background = trackBrush;
            High.BorderBrush = hairlineBrush;
            HighLabel.Foreground = secondaryBrush;
            ToolTipService.SetToolTip(High, "+CLIP");
            AutomationProperties.SetName(High, "Positive CLIP");
        }

        var negClips = ballistics.VisibleNegativeClips;
        if (negClips > 0)
        {
            Low.Background = dangerBrush;
            Low.BorderBrush = dangerBrush;
            LowLabel.Foreground = WhiteBrush;
            var tip = string.Format(culture, localize("RfClipNegativeTooltip"), negClips);
            ToolTipService.SetToolTip(Low, tip);
            AutomationProperties.SetName(Low, tip);
        }
        else
        {
            Low.Background = trackBrush;
            Low.BorderBrush = hairlineBrush;
            LowLabel.Foreground = secondaryBrush;
            ToolTipService.SetToolTip(Low, "−CLIP");
            AutomationProperties.SetName(Low, "Negative CLIP");
        }
    }

    private void ClearHigh(object sender, RoutedEventArgs args)
    {
        ballistics.ResetPositiveClipLatch();
        RefreshClipBadges();
    }

    private void ClearLow(object sender, RoutedEventArgs args)
    {
        ballistics.ResetNegativeClipLatch();
        RefreshClipBadges();
    }
}
