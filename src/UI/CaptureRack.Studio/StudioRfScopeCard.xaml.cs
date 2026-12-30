using CaptureRack.App;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfScopeCard : Grid
{
    private readonly RfWaveformRefresh refresh = new();
    private RfDecoderSession? decoderSession;
    private bool filePlayback;

    public StudioRfScopeCard()
    {
        InitializeComponent();
        RfScopeSource.SelectionChanged += (_, _) =>
        {
            ApplyDecoderScope();
            RefreshSignal();
        };
    }

    internal void BindDecoderScope(RfDecoderSession? session, bool playback = false)
    {
        decoderSession = session;
        filePlayback = playback;
        ApplyDecoderScope();
    }

    internal RfScopeSignal SelectedSignal => (RfScopeSignal)RfScopeSource.SelectedIndex;

    private void ApplyDecoderScope() => decoderSession?.SelectScope(filePlayback, SelectedSignal);

    internal event Action? SignalChanged;

    internal void InitializeSignals(Func<string, string> label)
    {
        StudioRfScopeChoices.Populate(RfScopeSource, label);
        ScopeFft.IdleText = label("ScopeWaiting");
    }

    internal void ApplyLanguage(Func<string, string> label)
    {
        StudioRfScopeChoices.ApplyLanguage(RfScopeSource, label);
        ScopeFft.IdleText = label("ScopeWaiting");
        // Refresh localized headings and switch status without selecting a different signal.
        SignalChanged?.Invoke();
    }

    internal void SetAvailableSignals(bool video, bool headSwitch)
    {
        for (int i = 0; i < RfScopeSource.Items.Count; i++)
            ((ComboBoxItem)RfScopeSource.Items[i]).IsEnabled =
                RfScopePresentation.CanSelect((RfScopeSignal)i, video, headSwitch);
        if (!RfScopePresentation.CanSelect(SelectedSignal, video, headSwitch))
            RfScopeSource.SelectedIndex = (int)RfScopeSignal.Input;
    }

    internal void ClearPictureSignal()
    {
        if (RfScopePresentation.UsesPicture(SelectedSignal)) ClearSignal();
    }

    internal void ResetInput(bool keepPictureSignal)
    {
        ScopeFft.Clear();
        if (!keepPictureSignal || SelectedSignal == RfScopeSignal.Input) ClearTraces();
    }

    internal void RefreshSignal()
    {
        ClearSignal();
        SignalChanged?.Invoke();
    }

    private void ClearSignal()
    {
        ClearTraces();
        RfScopeValue.Text = "";
    }

    internal void ClearTraces()
    {
        refresh.Reset();
        RfScopeViewbox.First.Points.Clear();
        RfScopeViewbox.Second.Points.Clear();
    }

    internal void PaintInput(RfMeasurement? measurement, bool paced)
    {
        if (measurement != null && Visibility == Visibility.Visible && SelectedSignal == RfScopeSignal.Input &&
            refresh.TryPaint(measurement, Environment.TickCount64, paced))
            RfScopeViewbox.Show(measurement);
    }

    internal void DrawDecoded(RfPreviewDecoder.FieldPair pair, int fieldMode, bool firstField, bool fullRaster, Func<string, string> label)
    {
        var signal = SelectedSignal;
        if (!RfScopePresentation.UsesPicture(signal)) return;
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
