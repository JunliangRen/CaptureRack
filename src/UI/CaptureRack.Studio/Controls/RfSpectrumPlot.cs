using System.Globalization;
using CaptureRack.Monitoring.Rf;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace CaptureRack.App.Controls;

public sealed partial class RfSpectrumPlot : Canvas
{
    private const double Left = 38, Top = 8, Right = 24, Bottom = 22;
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private readonly Border frame = new() { CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
    private readonly Canvas grid = new();
    private readonly TextBlock idleLabel = new() { FontSize = 12, TextAlignment = TextAlignment.Center, Visibility = Visibility.Collapsed };
    private Polyline trace = Line(255, 204, 75);
    private Polyline trail = Line(52, 153, 196);
    private Polyline olderTrail = Line(51, 79, 131);
    private RfFftFrame? displayedFrame;
    private float[]? lastLevels;
    private int lastLevelCount;
    private double lowHz, highHz;
    private double floorDbfs = -120;
    private long lastUpdate;
    private bool showFrame;

    public bool ShowFrame
    {
        get => showFrame;
        set
        {
            if (showFrame == value) return;
            showFrame = value;
            frame.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            Background = StudioBrushes.Transparent;
            UpdateFrameBounds();
        }
    }

    public string IdleText
    {
        get => idleLabel.Text;
        set
        {
            if (idleLabel.Text == value) return;
            idleLabel.Text = value;
            PositionIdleLabel();
        }
    }

    public RfSpectrumPlot()
    {
        Background = StudioBrushes.Transparent;
        IsHitTestVisible = false;
        Children.Add(frame);
        Children.Add(grid);
        Children.Add(olderTrail);
        Children.Add(trail);
        Children.Add(trace);
        Children.Add(idleLabel);
        Loaded += (_, _) => RefreshTheme();
        SizeChanged += (_, _) =>
        {
            UpdateFrameBounds();
            Rebuild();
        };
    }

    private static SolidColorBrush Brush(byte r, byte g, byte b) =>
        new(Color.FromArgb(255, r, g, b));

    private static Polyline Line(byte r, byte g, byte b) =>
        new() { Stroke = Brush(r, g, b), StrokeThickness = 1, StrokeLineJoin = PenLineJoin.Round };

    public void RefreshTheme()
    {
        Background = StudioBrushes.Transparent;
        frame.Background = StudioBrushes.Resolve(this, "StudioStageCanvasBrush");
        frame.BorderBrush = StudioBrushes.Resolve(this, "StudioMonitorBezelBrush");
        idleLabel.Foreground = StudioBrushes.Resolve(this, "StudioTextMutedBrush");
        Rebuild();
    }

    public void Clear()
    {
        displayedFrame = null;
        lastLevelCount = 0;
        trace.Points.Clear();
        trail.Points.Clear();
        olderTrail.Points.Clear();
        Rebuild();
    }

    internal void Show(RfFftFrame spectrum)
    {
        if (ReferenceEquals(displayedFrame, spectrum)) return;
        Show(spectrum.Levels, spectrum.StartHz, spectrum.EndHz);
        displayedFrame = spectrum;
    }

    public void Show(ReadOnlySpan<float> levels, double startHz, double endHz) => Show(levels, startHz, endHz, -120);

    public void Show(ReadOnlySpan<float> levels, double startHz, double endHz, double minimumDbfs)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(minimumDbfs, 0);
        if (!double.IsFinite(minimumDbfs))
            throw new ArgumentOutOfRangeException(nameof(minimumDbfs));
        if (levels.IsEmpty)
        {
            Clear();
            return;
        }
        displayedFrame = null;
        bool axisChanged = lastLevelCount == 0 || Math.Abs(startHz - lowHz) > 1e-3 || Math.Abs(endHz - highHz) > 1e-3 ||
            floorDbfs != minimumDbfs || levels.Length != lastLevelCount;
        if (lastLevels is null || lastLevels.Length != levels.Length)
            lastLevels = new float[levels.Length];
        levels.CopyTo(lastLevels);
        lastLevelCount = levels.Length;
        lowHz = startHz;
        highHz = endHz;
        floorDbfs = minimumDbfs;
        idleLabel.Visibility = Visibility.Collapsed;
        long now = Environment.TickCount64;
        if (axisChanged)
            Rebuild();
        else
        {
            if (now - lastUpdate < 500)
            {
                (olderTrail.Stroke, trail.Stroke, trace.Stroke) = (trace.Stroke, olderTrail.Stroke, trail.Stroke);
                (trace, trail, olderTrail) = (olderTrail, trace, trail);
                SetZIndex(olderTrail, 1);
                SetZIndex(trail, 2);
                SetZIndex(trace, 3);
            }
            else
            {
                olderTrail.Points.Clear();
                trail.Points.Clear();
            }
            DrawTrace();
        }
        lastUpdate = now;
    }

    private double PlotWidth => Math.Max(0, ActualWidth - Left - Right);
    private double PlotHeight => Math.Max(0, ActualHeight - Top - Bottom);

    private void UpdateFrameBounds()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        frame.Width = ActualWidth;
        frame.Height = ActualHeight;
    }

    private void PositionIdleLabel()
    {
        var show = lastLevelCount == 0 && !string.IsNullOrWhiteSpace(idleLabel.Text) && PlotWidth >= 60 && PlotHeight >= 30;
        idleLabel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        idleLabel.Measure(new Size(PlotWidth, PlotHeight));
        SetLeft(idleLabel, Left + Math.Max(0, (PlotWidth - idleLabel.DesiredSize.Width) / 2));
        SetTop(idleLabel, Top + Math.Max(0, (PlotHeight - idleLabel.DesiredSize.Height) / 2));
    }

    private void DrawTrace()
    {
        if (lastLevels is null || lastLevelCount < 2 || PlotWidth < 1 || PlotHeight < 1) return;
        // Select the strongest bin per display column so a narrow carrier survives resizing.
        int columns = Math.Min(lastLevelCount, Math.Max(2, (int)PlotWidth + 1));
        var points = new PointCollection();
        for (int x = 0; x < columns; x++)
        {
            int first = x * lastLevelCount / columns;
            int next = (x + 1) * lastLevelCount / columns;
            int peak = first;
            for (int i = first + 1; i < next; i++)
                if (lastLevels[i] > lastLevels[peak]) peak = i;
            points.Add(new Point(Left + PlotWidth * peak / (lastLevelCount - 1),
                Top + PlotHeight * Math.Clamp(lastLevels[peak] / floorDbfs, 0, 1)));
        }
        trace.Points = points;
    }

    private void Rebuild()
    {
        grid.Children.Clear();
        trail.Points.Clear();
        olderTrail.Points.Clear();
        trace.Points.Clear();
        if (PlotWidth < 1 || PlotHeight < 1)
        {
            idleLabel.Visibility = Visibility.Collapsed;
            return;
        }
        var rule = StudioBrushes.Resolve(this, "StudioSpectrumGridBrush");
        var ink = StudioBrushes.Resolve(this, "StudioSpectrumAxisBrush");
        void Tick(double x, double y, double x2, double y2, string text, bool horizontal)
        {
            grid.Children.Add(new Line { X1 = x, Y1 = y, X2 = x2, Y2 = y2, Stroke = rule, StrokeThickness = 1 });
            var label = new TextBlock { Text = text, Foreground = ink, FontSize = 10, FontFamily = MonoFont };
#if WINDOWS
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
#endif
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (horizontal)
            {
                SetLeft(label, Math.Max(0, Left - 5 - label.DesiredSize.Width));
                SetTop(label, y - label.DesiredSize.Height / 2);
            }
            else
            {
                var maxLeft = Math.Max(Left, ActualWidth - 4 - label.DesiredSize.Width);
                SetLeft(label, Math.Clamp(x - label.DesiredSize.Width / 2, Left, maxLeft));
                SetTop(label, y2 + 2);
            }
            grid.Children.Add(label);
        }
        var dbStep = floorDbfs == -120
            ? PlotHeight >= 480 ? 5 : PlotHeight >= 240 ? 10 : PlotHeight >= 120 ? 20 : 60
            : Math.Max(1, Math.Round(-floorDbfs / 30) * 10);
        for (double db = 0; db > floorDbfs + dbStep / 2; db -= dbStep)
        {
            double y = Top + PlotHeight * db / floorDbfs;
            Tick(Left, y, Left + PlotWidth, y, db.ToString(CultureInfo.CurrentCulture), true);
        }
        Tick(Left, Top + PlotHeight, Left + PlotWidth, Top + PlotHeight, floorDbfs.ToString("0.#", CultureInfo.CurrentCulture), true);
        var unit = new TextBlock { Text = "dBFS", Foreground = ink, FontSize = 10, FontFamily = MonoFont };
        unit.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(unit, Math.Max(2, Left - 5 - unit.DesiredSize.Width));
        SetTop(unit, Top + PlotHeight + 2);
        grid.Children.Add(unit);

        if (lastLevelCount < 2 || highHz <= lowHz)
        {
            for (var q = 1; q <= 3; q++)
            {
                var x = Left + PlotWidth * q / 4.0;
                grid.Children.Add(new Line { X1 = x, Y1 = Top, X2 = x, Y2 = Top + PlotHeight, Stroke = rule, StrokeThickness = 1, Opacity = 0.55 });
            }
            PositionIdleLabel();
            return;
        }

        double span = highHz - lowHz;
        double target = span / Math.Clamp(Math.Floor(PlotWidth / 80), 1, 24);
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(target)));
        double factor = target / magnitude;
        double step = (factor <= 1 ? 1 : factor <= 2 ? 2 : factor <= 5 ? 5 : 10) * magnitude;
        for (double hz = Math.Ceiling(lowHz / step) * step; hz <= highHz; hz += step)
        {
            double x = Left + PlotWidth * (hz - lowHz) / span;
            string label = hz == 0 ? "0 Hz" : Math.Abs(hz) >= 1e6 ? $"{hz / 1e6:G4} MHz" : $"{hz / 1000:G4} kHz";
            Tick(x, Top, x, Top + PlotHeight, label, false);
        }
        idleLabel.Visibility = Visibility.Collapsed;
        DrawTrace();
    }
}
