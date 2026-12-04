using System.Diagnostics;
using System.Globalization;
using CaptureRack.App;
using CaptureRack.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace CaptureRack.Studio;

public sealed partial class StudioSpectrumBody : UserControl
{
    private float[]? spectrumPeakHoldValues;
    private IReadOnlyList<float>? lastPaintedSpectrum;
    private long lastSpectrumPaint;

    private Size rfPcmPlotSize;

    public StudioSpectrumBody() => InitializeComponent();

    internal void Clear()
    {
        spectrumPeakHoldValues = null;
        lastPaintedSpectrum = null;
        lastSpectrumPaint = 0;
        rfPcmPlotSize = default;
        SpectrumTrace.Points.Clear();
        SpectrumPeakHold.Points.Clear();
        SpectrumFill.Points.Clear();
        PaintScale(null, CultureInfo.InvariantCulture);
        SpectrumMinFrequency.Text = "0 Hz";
        SpectrumMidFrequency.Text = SpectrumMaxFrequency.Text = "—";
    }

    internal void SetScale(uint sampleRate, double floorDbfs, CultureInfo culture)
    {
        SpectrumMidFrequency.Text = (sampleRate / 4000d).ToString("0.##", culture) + " kHz";
        SpectrumMaxFrequency.Text = (sampleRate / 2000d).ToString("0.##", culture) + " kHz";
        PaintScale(floorDbfs, culture);
    }

    internal void PaintScale(double? floorDbfs, CultureInfo culture)
    {
        SpectrumLevelAxis.Children.Clear();
        SpectrumGridLines.Children.Clear();
        var width = SpectrumPlot.ActualWidth - 2;
        var height = SpectrumPlot.ActualHeight - 2;
        if (floorDbfs is not < 0 || width <= 0 || height <= 0)
            return;

        var floor = floorDbfs.Value;
        var step = Math.Max(1, Math.Round(-floor / 30) * 10);
        var levels = new[] { 0, -step, -2 * step, floor };
        var gridBrush = StudioBrushes.Resolve(this, "StudioSpectrumGridBrush");
        var axisBrush = StudioBrushes.Resolve(this, "StudioSpectrumAxisBrush");
        var labels = levels.Select(level => new TextBlock
        {
            Text = level.ToString("0.#", culture),
            FontSize = 10,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            Foreground = axisBrush,
            TextAlignment = TextAlignment.Right
        }).ToArray();
        foreach (var label in labels)
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        var labelWidth = Math.Ceiling(labels.Max(label => label.DesiredSize.Width));
        SpectrumLevelColumn.Width = new GridLength(Math.Max(34, labelWidth + 10));

        for (var i = 0; i < levels.Length; i++)
        {
            var y = SpectrumLevelY(levels[i], floor, height);
            SpectrumGridLines.Children.Add(new Microsoft.UI.Xaml.Shapes.Line
            {
                X1 = 1, X2 = 1 + width, Y1 = y, Y2 = y, Stroke = gridBrush, StrokeThickness = 1
            });

            var label = labels[i];
            label.Width = SpectrumLevelColumn.Width.Value - 8;
            Canvas.SetTop(label, Math.Max(0, y - label.DesiredSize.Height / 2));
            SpectrumLevelAxis.Children.Add(label);
        }

        for (var q = 1; q <= 3; q++)
        {
            var x = 1 + width * q / 4.0;
            SpectrumGridLines.Children.Add(new Microsoft.UI.Xaml.Shapes.Line
            {
                X1 = x, X2 = x, Y1 = 1, Y2 = 1 + height, Stroke = gridBrush, StrokeThickness = 1, Opacity = 0.55
            });
        }
    }

    private static double SpectrumLevelY(double dbfs, double floorDbfs, double height) =>
        1 + Math.Clamp(dbfs / floorDbfs, 0, 1) * height;

    internal void PaintRfPcm(StereoLevels window, CultureInfo culture)
    {
        var size = new Size(SpectrumPlot.ActualWidth, SpectrumPlot.ActualHeight);
        if (size.Width <= 2 || size.Height <= 2) return;
        bool resized = size != rfPcmPlotSize;
        if (resized || SpectrumLevelAxis.Children.Count == 0)
            SetScale(window.SampleRate, window.SpectrumFloorDbfs, culture);
        rfPcmPlotSize = size;
        Paint(window, force: resized);
    }

    internal void Paint(StereoLevels? window, bool force = false)
    {
        if (window?.Spectrum is not { Count: >= 2 } spectrum) return;
        var floorDbfs = window.SpectrumFloorDbfs;
        var width = SpectrumPlot.ActualWidth - 2;
        var height = SpectrumPlot.ActualHeight - 2;
        if (width <= 0 || height <= 0)
            return;
        if (!force && ReferenceEquals(lastPaintedSpectrum, spectrum))
            return;

        var now = Stopwatch.GetTimestamp();
        if (!force && lastSpectrumPaint != 0 && Stopwatch.GetElapsedTime(lastSpectrumPaint, now).TotalMilliseconds < 32)
            return;

        lastPaintedSpectrum = spectrum;

        if (spectrumPeakHoldValues is null || spectrumPeakHoldValues.Length != spectrum.Count)
        {
            spectrumPeakHoldValues = new float[spectrum.Count];
            Array.Fill(spectrumPeakHoldValues, (float)floorDbfs);
        }

        var peakDecay = lastSpectrumPaint == 0 ? 0 : 5.4 * Stopwatch.GetElapsedTime(lastSpectrumPaint, now).TotalSeconds;
        lastSpectrumPaint = now;
        var tracePoints = new PointCollection();
        var fillPoints = new PointCollection();
        var peakPoints = new PointCollection();
        var bottomY = 1 + height;
        fillPoints.Add(new Point(1, bottomY));

        for (var bin = 0; bin < spectrum.Count; bin++)
        {
            var x = 1 + bin * width / (spectrum.Count - 1);
            var value = spectrum[bin];
            var y = SpectrumLevelY(value, floorDbfs, height);
            tracePoints.Add(new Point(x, y));
            fillPoints.Add(new Point(x, y));

            var held = spectrumPeakHoldValues[bin];
            held = value >= held ? value : (float)Math.Max(floorDbfs, held - peakDecay);
            spectrumPeakHoldValues[bin] = held;
            peakPoints.Add(new Point(x, SpectrumLevelY(held, floorDbfs, height)));
        }

        fillPoints.Add(new Point(1 + width, bottomY));
        SpectrumTrace.Points = tracePoints;
        SpectrumFill.Points = fillPoints;
        SpectrumPeakHold.Points = peakPoints;
    }
}
