using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml.Media;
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

    internal RfScopeSignal SelectedSignal => (RfScopeSignal)RfScopeSource.SelectedIndex;

    private void ApplyDecoderScope() => decoderSession?.SelectScope(filePlayback, SelectedSignal);

    internal void SetVideoAvailable(bool available)
    {
        for (int i = (int)RfScopeSignal.Luma; i <= (int)RfScopeSignal.ChromaV; i++)
            ((ComboBoxItem)RfScopeSource.Items[i]).IsEnabled = available;
        if (!available && SelectedSignal is RfScopeSignal.Luma or RfScopeSignal.ChromaU or RfScopeSignal.ChromaV)
            RfScopeSource.SelectedIndex = (int)RfScopeSignal.Input;
    }

    internal void ClearSignal()
    {
        RfScopeViewbox.First.Points.Clear();
        RfScopeViewbox.Second.Points.Clear();
        RfScopeValue.Text = "";
    }

    internal void DrawDecoded(RfPreviewDecoder.FieldPair pair, int fieldMode, bool firstField, bool fullRaster, Func<string, string> label)
    {
        var signal = SelectedSignal;
        if (signal is not (RfScopeSignal.HeadSwitch or RfScopeSignal.Luma or RfScopeSignal.ChromaU or RfScopeSignal.ChromaV)) return;
        var points = new PointCollection();
        void Add(double x, double y) => points.Add(new Point(x, y));
        if (signal == RfScopeSignal.HeadSwitch)
        {
            bool locked = RfSignalLine.PlotSwitch(pair.SwitchTrace, Add);
            RfScopeValue.Text = label(locked ? "RfHeadSwitchLocked" : "RfHeadSwitchNone");
            RfScopeValue.Foreground = StudioBrushes.Resolve(this, locked ? "StudioSignalLockBrush" : "StudioTextMutedBrush");
        }
        else
        {
            int component = (int)signal - (int)RfScopeSignal.Luma;
            var field = pair.SelectField(fieldMode, firstField);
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
        RfLegendPanel.Visibility = iq && SelectedSignal == RfScopeSignal.Input ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ShowSignal(bool iq, Func<string, string> label)
    {
        var signal = SelectedSignal;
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
