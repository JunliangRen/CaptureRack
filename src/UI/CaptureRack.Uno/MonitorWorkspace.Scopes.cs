using System.Globalization;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace
{
    private bool scopeControlsReady;
    private VideoScopeWaveformMode SelectedScopeMode => WaveformMode.SelectedIndex == 1
        ? VideoScopeWaveformMode.RgbParade : VideoScopeWaveformMode.Luma;
    private bool IreScale => WaveformScale.SelectedIndex == 1;

    private void ScopeOption_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!scopeControlsReady) return;
        SpeakerPreferences = SpeakerPreferences with
        {
            ScopeWaveformMode = SelectedScopeMode.ToString(),
            ScopeLumaScale = IreScale ? "Ire" : "Code"
        };
        session?.SetScopeDisplayMode(SelectedScopeMode, IreScale);
        // The converter may still be working on the previous mode.
        Waveform.Source = null;
        visibleScopes = null;
        RefreshScopeAxis();
        SaveSpeakerPreferences();
    }

    private void Scope_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!scopeControlsReady) return;
        UpdateWaveformSize();
        if (sender == Waveform && e.NewSize.Height != e.PreviousSize.Height)
            RefreshScopeAxis();
    }

    private void UpdateWaveformSize()
    {
        if (session is { RenderScopes: true } active && Waveform.ActualWidth > 0 && Waveform.ActualHeight > 0)
            active.SetScopeDisplaySize(Waveform.ActualWidth, Waveform.ActualHeight,
                Math.Min(VectorPlot.ActualWidth, VectorPlot.ActualHeight), XamlRoot?.RasterizationScale ?? 1);
    }

    private void PaintScope(VideoScopes scopes)
    {
        if (ReferenceEquals(visibleScopes, scopes) || scopes.WaveformMode != SelectedScopeMode || scopes.IreScale != IreScale)
            return;
        var (width, height, vectorSize) = scopes.Raster;
        PaintPixels(Waveform, scopes.LumaWaveform, width, height);
        PaintPixels(VectorPlot, scopes.Vectorscope, vectorSize, vectorSize);
        var updateAxis = visibleScopes?.LumaScaleBits != scopes.LumaScaleBits;
        visibleScopes = scopes;
        if (updateAxis)
            RefreshScopeAxis();
    }

    private void RefreshScopeAxis()
    {
        var height = Waveform.ActualHeight;
        var axis = new VideoScopeAxis(SelectedScopeMode, IreScale, visibleScopes?.LumaScaleBits);
        AutomationProperties.SetName(Waveform, SelectedScopeMode == VideoScopeWaveformMode.Luma ? "Luma waveform" : "RGB parade");
        WaveAxis.Children.Clear();
        if (height <= 0) return;
        // Use separate columns for reference codes and quarter-range ticks on short split panels.
        var compact = axis.ShowsCodeReferences && height < 300;
        var closeSetup = axis.ShowsSetup && (axis.Reference(0).FromTop - axis.Reference(VideoScopes.SetupIre).FromTop) * height < 14;
        WaveAxis.Width = compact ? (closeSetup ? 100 : 72) : closeSetup ? 66 : 40;
        for (var quarter = 0; quarter <= 4; quarter++)
        {
            var (value, position) = axis.Tick(quarter);
            AddTick(value, position, compact ? 36 : 0);
        }
        if (axis.ShowsCodeReferences)
        {
            var black = axis.Reference(0);
            var white = axis.Reference(100);
            AddTick(black.Value, black.FromTop, 0);
            AddTick(white.Value, white.FromTop, 0);
        }
        if (axis.ShowsSetup)
        {
            var setup = axis.Reference(VideoScopes.SetupIre);
            AddTick(setup.Value, setup.FromTop, closeSetup ? (compact ? 68 : 32) : 0);
        }

        void AddTick(double? value, double position, int right)
        {
            var tick = new TextBlock
            {
                Text = value?.ToString("0.#", CultureInfo.CurrentCulture) ?? "—", FontSize = 10,
                Width = 32, TextAlignment = TextAlignment.Right
            };
            Canvas.SetLeft(tick, WaveAxis.Width - tick.Width - right);
            Canvas.SetTop(tick, Math.Clamp(position * height - 7, 0, Math.Max(0, height - 14)));
            WaveAxis.Children.Add(tick);
        }
    }
}
