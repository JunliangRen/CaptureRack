using System.Globalization;
using System.Numerics;
using CaptureRack.App;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioWaveformCard : UserControl
{
    private VideoScopeAxis currentAxis = new(VideoScopeWaveformMode.Luma, false, null);

    internal event Action<VideoScopeWaveformMode>? WaveformSelected;
    internal event Action<bool>? IreScaleSelected;

    public StudioWaveformCard()
    {
        InitializeComponent();
        LumaAxis.SizeChanged += (_, _) => PositionLumaAxis(currentAxis);
    }

    private void SelectWaveform(object sender, RoutedEventArgs _)
    {
        if (sender is Button { Tag: string tag })
            WaveformSelected?.Invoke(tag == "RgbParade" ? VideoScopeWaveformMode.RgbParade : VideoScopeWaveformMode.Luma);
    }

    private void SelectScaleUnits(object sender, RoutedEventArgs _)
    {
        if (sender is Button { Tag: string tag }) IreScaleSelected?.Invoke(tag == "Ire");
    }

    internal void ApplyLanguage(Func<string, string> label)
    {
        ScopeScaleCodeBtn.Content = label("ScopeScaleCode");
        ToolTipService.SetToolTip(ScopeLumaBtn, label("LumaHeading"));
        ToolTipService.SetToolTip(ScopeParadeBtn, label("RgbParadeHeading"));
    }

    internal void SelectScale(VideoScopeWaveformMode mode, bool ire, Func<string, string> label)
    {
        bool parade = mode == VideoScopeWaveformMode.RgbParade;
        LumaHeading.Text = label(parade ? "RgbParadeHeading" : "LumaHeading");
        StudioNavigation.ApplySegmentState(this, ScopeLumaBtn, !parade);
        StudioNavigation.ApplySegmentState(this, ScopeParadeBtn, parade);
        StudioNavigation.ApplySegmentState(this, ScopeScaleCodeBtn, !ire);
        StudioNavigation.ApplySegmentState(this, ScopeScaleIreBtn, ire);
    }

    internal void ShowScale(VideoScopeAxis axis, int? inputBits, Func<string, string> label, CultureInfo culture)
    {
        RenderAxis(axis, culture);
        var (description, name) = VideoScopeLabels.Scale(axis, inputBits, label, culture);
        LumaScaleDescription.Text = description;
        AutomationProperties.SetName(WaveformPlot, name);
    }

    internal void ShowRange(VideoScopes? scopes, bool sourceLost, Func<string, string> label, CultureInfo culture)
    {
        var (text, severity) = VideoScopeLabels.Range(scopes, sourceLost, label, culture);
        ScopeStatus.Text = text;
        ScopeStatus.Foreground = StudioBrushes.Resolve(this, severity switch
        {
            TelemetrySeverity.Danger => "StudioDangerBrush",
            TelemetrySeverity.Caution => "StudioCautionBrush",
            TelemetrySeverity.Normal => "StudioSignalLockBrush",
            _ => "StudioTextMutedBrush"
        });
    }

    private void PositionLumaAxis(VideoScopeAxis axis)
    {
        var height = LumaAxis.ActualHeight;
        const double labelHeight = 12;
        var showCodeGuides = axis.ShowsCodeReferences;
        // Give full-range ticks and reference codes separate columns when the axis is short.
        var extraColumn = showCodeGuides && height < 300;
        var tickX = extraColumn ? -36 : 0;
        var width = new GridLength(extraColumn ? 72 : 38);
        if (LumaAxisColumn.Width != width)
            LumaAxisColumn.Width = width;
        void Position(TextBlock label, double y, double x = 0) =>
            label.Translation = new Vector3((float)x, (float)Math.Clamp(y - labelHeight / 2, 0, Math.Max(0, height - labelHeight)), 0);

        Position(LumaScaleTop, axis.Tick(4).FromTop * height, tickX);
        Position(LumaScaleHigh, axis.Tick(3).FromTop * height, tickX);
        Position(LumaScaleMid, axis.Tick(2).FromTop * height, tickX);
        Position(LumaScaleLow, axis.Tick(1).FromTop * height, tickX);
        Position(LumaScaleZero, axis.Tick(0).FromTop * height, tickX);
        LumaCodeWhite.Visibility = LumaCodeBlack.Visibility = showCodeGuides ? Visibility.Visible : Visibility.Collapsed;
        LumaScaleSetup.Visibility = axis.ShowsSetup ? Visibility.Visible : Visibility.Collapsed;
        var setup = axis.Reference(VideoScopes.SetupIre).FromTop * height;
        var black = axis.Reference(0).FromTop * height;
        if (showCodeGuides)
        {
            Position(LumaCodeWhite, axis.Reference(100).FromTop * height);
            Position(LumaCodeBlack, black);
            Position(LumaScaleSetup, setup, black - setup < labelHeight ? -16 : 0);
        }
        else if (axis.ShowsSetup)
        {
            Position(LumaScaleSetup, setup, black - setup < labelHeight ? -10 : 0);
        }
    }

    internal void RenderAxis(VideoScopeAxis axis, CultureInfo settingsCulture)
    {
        currentAxis = axis;
        PositionLumaAxis(axis);
        if (axis.ShowsSetup)
        {
            string Reference(double ire) => axis.Reference(ire).Value.ToString("0.#", settingsCulture);
            LumaCodeWhite.Text = Reference(100);
            LumaScaleSetup.Text = Reference(VideoScopes.SetupIre);
            LumaCodeBlack.Text = Reference(0);
        }
        string Tick(int quarter) => axis.Tick(quarter).Value?.ToString("0", settingsCulture) ?? "—";
        LumaScaleTop.Text = Tick(4);
        LumaScaleHigh.Text = Tick(3);
        LumaScaleMid.Text = Tick(2);
        LumaScaleLow.Text = Tick(1);
        LumaScaleZero.Text = Tick(0);
    }

}
