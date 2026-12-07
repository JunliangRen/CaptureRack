using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml.Media;
using VHSDecode.Preview;
using Windows.Foundation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfScopeCard : Grid
{
    private RfDecoderSession? decoderSession;
    private bool filePlayback;

    public StudioRfScopeCard()
    {
        InitializeComponent();
        RfScopeSource.SelectionChanged += (_, _) => ApplyDecoderScope();
    }

    internal void BindDecoderScope(RfDecoderSession? session, bool playback = false)
    {
        decoderSession = session;
        filePlayback = playback;
        ApplyDecoderScope();
    }

    private void ApplyDecoderScope() =>
        decoderSession?.SelectScope(filePlayback, (RfScopeSignal)RfScopeSource.SelectedIndex);

    internal void DrawDecoded(RfScopeSignal signal, PreviewField field, bool fullRaster, short[]? switchTrace, Func<string, string> label)
    {
        var points = new PointCollection();
        void Add(double x, double y) => points.Add(new Point(x, y));
        if (signal == RfScopeSignal.HeadSwitch)
        {
            bool locked = RfSignalLine.PlotSwitch(switchTrace, Add);
            RfScopeValue.Text = label(locked ? "RfHeadSwitchLocked" : "RfHeadSwitchNone");
            RfScopeValue.Foreground = StudioBrushes.Resolve(this, locked ? "StudioSignalLockBrush" : "StudioTextMutedBrush");
        }
        else
        {
            int component = (int)signal - (int)RfScopeSignal.Luma;
            var range = RfSignalLine.Plot(RfSignalLine.CenterRow(field, fullRaster), component, Add);
            RfScopeValue.Text = RfSignalLine.RangeText(range, component);
            RfScopeValue.Foreground = StudioBrushes.Resolve(this, "StudioTextSecondaryBrush");
        }
        RfScopeViewbox.First.Points = points;
    }

    internal void ShowInputChannels(bool iq)
    {
        RfLegendALabel.Text = iq ? "I" : "ADC";
        RfLegendBPanel.Visibility = iq ? Visibility.Visible : Visibility.Collapsed;
        RfLegendPanel.Visibility = iq && RfScopeSource.SelectedIndex == (int)RfScopeSignal.Input ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ShowSignal(RfScopeSignal signal, bool iq, Func<string, string> label)
    {
        bool fft = signal == RfScopeSignal.Spectrum;
        RfHeading.Text = fft ? "RF FFT" : label("RfWaveform");
        ScopeFft.Visibility = fft ? Visibility.Visible : Visibility.Collapsed;
        RfScopeAxisGrid.Visibility = RfScopeViewbox.Visibility = fft ? Visibility.Collapsed : Visibility.Visible;
        ShowInputChannels(iq);
        if (fft) return;
        string limit = RfScopePresentation.AxisLimit(signal);
        RfScaleHigh.Text = "+" + limit;
        RfScaleMiddle.Text = "0";
        RfScaleLow.Text = "−" + limit;
    }
}
