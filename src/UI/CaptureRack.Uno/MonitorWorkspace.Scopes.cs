using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace
{
    private bool scopeControlsReady;
    private Image VectorPlot => VectorBody.VectorPlot;
    private Image Waveform => LumaCard.WaveformPlot;
    private VideoScopeSelection scopeSelection;

    private void ApplyScopeSelection()
    {
        session?.SetScopeDisplayMode(scopeSelection.Mode, scopeSelection.Ire);
        if (cameraFeed != null)
        {
            cameraFeed.ScopeWaveformMode = scopeSelection.Mode;
            cameraFeed.ScopeIreScale = scopeSelection.Ire;
        }
        // The converter may still be working on the previous mode.
        Waveform.Source = null;
        visibleScopes = null;
        RefreshScopeAxis();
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
        if (cameraFeed is { RenderScopes: true } feed && Waveform.ActualWidth > 0 && Waveform.ActualHeight > 0)
            feed.SetScopeDisplaySize(Waveform.ActualWidth, Waveform.ActualHeight,
                Math.Min(VectorPlot.ActualWidth, VectorPlot.ActualHeight), XamlRoot?.RasterizationScale ?? 1);
        if (session is { RenderScopes: true } active && Waveform.ActualWidth > 0 && Waveform.ActualHeight > 0)
            active.SetScopeDisplaySize(Waveform.ActualWidth, Waveform.ActualHeight,
                Math.Min(VectorPlot.ActualWidth, VectorPlot.ActualHeight), XamlRoot?.RasterizationScale ?? 1);
    }

    private void PaintScope(VideoScopes scopes)
    {
        if (ReferenceEquals(visibleScopes, scopes) || scopes.WaveformMode != scopeSelection.Mode || scopes.IreScale != scopeSelection.Ire)
            return;
        InstrumentDeck.PaintVideo(scopes);
        var updateAxis = visibleScopes?.LumaScaleBits != scopes.LumaScaleBits || visibleScopes?.InputBits != scopes.InputBits;
        visibleScopes = scopes;
        if (updateAxis)
            RefreshScopeAxis();
        else
            RefreshScopeRange();
    }

    private void RefreshScopeRange() =>
        LumaCard.ShowRange(visibleScopes, frame?.NoInput == true, StudioLabels.Get, StudioLabels.Culture);

    private void RefreshScopeAxis()
    {
        var axis = new VideoScopeAxis(scopeSelection.Mode, scopeSelection.Ire, visibleScopes?.LumaScaleBits);
        LumaCard.ShowScale(axis, visibleScopes?.InputBits, StudioLabels.Get, StudioLabels.Culture);
        RefreshScopeRange();
        LumaCard.SelectScale(scopeSelection.Mode, scopeSelection.Ire, StudioLabels.Get);
    }
}
