using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace CaptureRack.App.Controls;

public sealed partial class RfSpectrumPlot : Canvas
{
    private const double Left = 38, Top = 8, Right = 28, Bottom = 24;
    private readonly Canvas grid = new();
    private Polyline trace = Line(255, 204, 75);
    private Polyline trail = Line(52, 153, 196);
    private Polyline olderTrail = Line(51, 79, 131);
    private float[]? lastLevels;
    private double lowHz, highHz;
    private long lastUpdate;

    public RfSpectrumPlot()
    {
        Background = Brush(24, 26, 34);
        IsHitTestVisible = false;
        Children.Add(grid);
        Children.Add(olderTrail);
        Children.Add(trail);
        Children.Add(trace);
        SizeChanged += (_, _) => Rebuild();
    }

    private static SolidColorBrush Brush(byte r, byte g, byte b) =>
        new(Color.FromArgb(255, r, g, b));

    private static Polyline Line(byte r, byte g, byte b) =>
        new() { Stroke = Brush(r, g, b), StrokeThickness = 1, StrokeLineJoin = PenLineJoin.Round };

    public void Clear()
    {
        lastLevels = null;
        trace.Points.Clear();
        trail.Points.Clear();
        olderTrail.Points.Clear();
        grid.Children.Clear();
    }

    public void Show(float[] levels, double startHz, double endHz)
    {
        bool axisChanged = lastLevels is null || startHz != lowHz || endHz != highHz || levels.Length != lastLevels.Length;
        lastLevels = levels;
        lowHz = startHz;
        highHz = endHz;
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

    private void DrawTrace()
    {
        if (lastLevels is null || PlotWidth < 1 || PlotHeight < 1) return;
        // Select the strongest bin per display column so a narrow carrier survives resizing.
        int columns = Math.Min(lastLevels.Length, Math.Max(2, (int)PlotWidth + 1));
        var points = new PointCollection();
        for (int x = 0; x < columns; x++)
        {
            int first = x * lastLevels.Length / columns;
            int next = (x + 1) * lastLevels.Length / columns;
            int peak = first;
            for (int i = first + 1; i < next; i++)
                if (lastLevels[i] > lastLevels[peak]) peak = i;
            points.Add(new Point(Left + PlotWidth * peak / (lastLevels.Length - 1),
                Top - PlotHeight * Math.Clamp(lastLevels[peak], -120, 0) / 120));
        }
        trace.Points = points;
    }

    private void Rebuild()
    {
        grid.Children.Clear();
        trail.Points.Clear();
        olderTrail.Points.Clear();
        trace.Points.Clear();
        if (lastLevels is null || PlotWidth < 1 || PlotHeight < 1) return;
        var rule = Brush(61, 65, 79);
        var ink = Brush(177, 183, 198);
        void Tick(double x, double y, double x2, double y2, string text, bool horizontal)
        {
            grid.Children.Add(new Microsoft.UI.Xaml.Shapes.Line { X1 = x, Y1 = y, X2 = x2, Y2 = y2, Stroke = rule, StrokeThickness = 1 });
            var label = new TextBlock { Text = text, Foreground = ink, FontSize = 10 };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            SetLeft(label, horizontal ? Left - 4 - label.DesiredSize.Width : x - label.DesiredSize.Width / 2);
            SetTop(label, horizontal ? y - label.DesiredSize.Height / 2 : y2 + 2);
            grid.Children.Add(label);
        }
        int dbStep = PlotHeight >= 480 ? 5 : PlotHeight >= 240 ? 10 : PlotHeight >= 120 ? 20 : 60;
        for (int db = 0; db >= -120; db -= dbStep)
        {
            double y = Top - PlotHeight * db / 120;
            Tick(Left, y, Left + PlotWidth, y, db.ToString(), true);
        }
        var unit = new TextBlock { Text = "dBFS", Foreground = ink, FontSize = 10 };
        SetLeft(unit, 0);
        SetTop(unit, Top + PlotHeight + 2);
        grid.Children.Add(unit);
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
        DrawTrace();
    }
}
