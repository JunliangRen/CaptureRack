using CaptureRack.Monitoring.Rf;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace CaptureRack.Studio;

public sealed partial class StudioRfWaveform : Grid
{
    public StudioRfWaveform() => InitializeComponent();

    internal Polyline First => RfTraceA;
    internal Polyline Second => RfTraceB;

    internal void Show(RfMeasurement measurement)
    {
        First.Points = Project(measurement.A, measurement.FullScale);
        if (measurement.B is { } q) Second.Points = Project(q, measurement.FullScale);
        else Second.Points.Clear();
    }

    private static PointCollection Project(RfLevels levels, int fullScale)
    {
        var points = new PointCollection();
        foreach (var (x, y) in RfWaveform.Project(levels, fullScale))
            points.Add(new Point(x, y));
        return points;
    }
}
