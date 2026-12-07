using System.Globalization;
using CaptureRack.App;
using CaptureRack.App.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioInstrumentDeck : Grid
{
    private long rfAudioGeneration = -1;

    public StudioInstrumentDeck() => InitializeComponent();

    internal void Apply(WorkspaceLayout layout)
    {
        var grid = StudioInstrumentLayout.For(layout);
        RfAdcRow.Height = Weight(grid.InputRow);
        VideoInstrumentsRow.Height = Weight(grid.PanelRow);
        RowSpacing = grid.RowSpacing;
        RfStage.Visibility = Visible(grid.ShowInput);
        InstrumentsHost.Visibility = Visible(grid.ShowPanels);
        if (!grid.ShowPanels) return;
        InstrumentCol0.Width = Weight(grid.PrimaryColumn);
        InstrumentCol1.Width = Weight(grid.SecondaryColumn);
        InstrumentsHost.ColumnSpacing = grid.ColumnSpacing;
        LumaCard.Visibility = Visible(layout.ShowsLuma);
        SplitRightSwitcher.Visibility = Visible(layout.ShowsInstrumentSwitcher);
        SelectPanel(layout.PanelInstrument, layout.Mode);
    }

    internal VideoScopeDisplaySize? ScopeDisplaySize => VideoScopeDisplaySize.FromLayout(
        LumaCard.WaveformPlot.ActualWidth, LumaCard.WaveformPlot.ActualHeight,
        VectorBody.VectorPlot.ActualWidth, VectorBody.VectorPlot.ActualHeight, XamlRoot?.RasterizationScale ?? 1);

    internal void PaintVideo(CaptureRack.DeckLink.VideoScopes scopes)
    {
        var (width, height, vectorSize) = scopes.Raster;
        PaintPixels(LumaCard.WaveformPlot, scopes.LumaWaveform, width, height);
        if (VectorBody.Visibility == Visibility.Visible)
            PaintPixels(VectorBody.VectorPlot, scopes.Vectorscope, vectorSize, vectorSize);
    }

    internal static void PaintPixels(Image target, byte[] pixels, int width, int height)
    {
        if (target.Source is not WriteableBitmap bitmap || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
        {
            bitmap = new WriteableBitmap(width, height);
            target.Source = bitmap;
        }
        using var stream = bitmap.PixelBuffer.AsStream();
        stream.Write(pixels, 0, checked(width * height * 4));
        bitmap.Invalidate();
    }

    internal void SelectPanel(SplitSecondaryInstrument instrument, WorkspaceLayoutMode mode)
    {
        SplitRightSwitcher.SetActive(instrument);
        VectorBody.Visibility = Visible(instrument == SplitSecondaryInstrument.Vector);
        SpectrumBody.Visibility = Visible(instrument == SplitSecondaryInstrument.Spectrum);
        EventsBody.Visibility = Visible(instrument == SplitSecondaryInstrument.Events);
        EventsToolbar.Visibility = Visible(instrument == SplitSecondaryInstrument.Events && mode == WorkspaceLayoutMode.Events);
    }

    internal void ShowCaption(InstrumentCaption caption)
    {
        if (SecondaryInstrumentTitle.Text != caption.Title) SecondaryInstrumentTitle.Text = caption.Title;
        SetSubtitle(caption.Subtitle);
    }

    private bool ShowsScopeFft => RfStage.Visibility == Visibility.Visible && RfStage.ScopeFft.Visibility == Visibility.Visible;
    private bool ShowsInstrumentFft => InstrumentsHost.Visibility == Visibility.Visible &&
        SpectrumBody.Visibility == Visibility.Visible && SpectrumBody.InstrumentFft.Visibility == Visibility.Visible;
    internal bool ShowsRfSpectrum => ShowsScopeFft || ShowsInstrumentFft;

    internal void PaintRfSpectrum(RfFftFrame frame)
    {
        if (ShowsScopeFft) RfStage.ScopeFft.Show(frame);
        if (ShowsInstrumentFft)
        {
            SetSubtitle(frame.IsIq ? "RF · I/Q" : "RF · ADC");
            SpectrumBody.InstrumentFft.Show(frame);
        }
    }

    private readonly RfSpectrumSelection rfSpectrum = new();
    internal bool PcmSpectrumSelected => rfSpectrum.PcmSelected;
    internal event Action? RfSpectrumChanged;

    internal void ConfigureRfSpectrum(bool active, bool hasAudio)
    {
        rfSpectrum.Configure(active, hasAudio);
        ApplyRfSpectrumSelection();
    }

    private void ApplyRfSpectrumSelection()
    {
        RfSpectrumSwitcher.Visibility = Visible(rfSpectrum.CanChoosePcm && SpectrumBody.Visibility == Visibility.Visible);
        StudioNavigation.ApplySegmentState(this, RfSpectrumRfBtn, !rfSpectrum.PcmSelected);
        StudioNavigation.ApplySegmentState(this, RfSpectrumPcmBtn, rfSpectrum.PcmSelected);
        SpectrumBody.InstrumentFft.Visibility = Visible(rfSpectrum.ShowRfPlot);
    }

    private void RfSpectrumSource_Click(object sender, RoutedEventArgs e)
    {
        if (!rfSpectrum.Select(sender is Button { Tag: "PCM" })) return;
        ApplyRfSpectrumSelection();
        SpectrumBody.InstrumentFft.Clear();
        SpectrumBody.Clear();
        RfSpectrumChanged?.Invoke();
    }

    internal void ResetRfAudio(BroadcastMeterControl meter)
    {
        rfAudioGeneration = -1;
        meter.Reset();
    }

    internal void PaintRfAudio(RfPreviewAudio source, BroadcastMeterControl meter, bool showSpectrum,
        string waiting, CultureInfo meterCulture, CultureInfo scaleCulture)
    {
        var reading = source.ReadForDisplay(showSpectrum);
        if (reading.Generation != rfAudioGeneration)
        {
            meter.Reset();
            SpectrumBody.Clear();
            rfAudioGeneration = reading.Generation;
        }
        meter.SetPreviewTrackStatus(reading.MeterStatus(waiting), waiting: !reading.Locked);
        if (reading is { Locked: true, Levels: { } levels }) meter.UpdateLevels(levels, meterCulture);
        if (showSpectrum)
        {
            SetSubtitle(reading.Track ?? "PCM");
            if (reading is { Locked: true, SpectrumWindow: { } pcm })
                SpectrumBody.PaintRfPcm(pcm, scaleCulture);
        }
        meter.StepBallistics();
    }

    private void SetSubtitle(string text)
    {
        if (SecondaryInstrumentSubtitle.Text != text) SecondaryInstrumentSubtitle.Text = text;
    }

    private static GridLength Weight(double weight) =>
        weight > 0 ? new GridLength(weight, GridUnitType.Star) : new GridLength(0);
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
