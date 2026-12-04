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
    private Image VectorPlot => VectorBody.VectorPlot;
    private Image Waveform => LumaCard.WaveformPlot;
    private VideoScopeWaveformMode SelectedScopeMode => SpeakerPreferences.ScopeWaveformMode == "RgbParade"
        ? VideoScopeWaveformMode.RgbParade : VideoScopeWaveformMode.Luma;
    private bool IreScale => SpeakerPreferences.ScopeLumaScale == "Ire";

    private void SelectScopeOption(object sender, RoutedEventArgs args)
    {
        SpeakerPreferences = (((Button)sender).Tag as string) switch
        {
            "Luma" => SpeakerPreferences with { ScopeWaveformMode = "Luma" },
            "RgbParade" => SpeakerPreferences with { ScopeWaveformMode = "RgbParade" },
            "Ire" => SpeakerPreferences with { ScopeLumaScale = "Ire" },
            _ => SpeakerPreferences with { ScopeLumaScale = "Code" }
        };
        session?.SetScopeDisplayMode(SelectedScopeMode, IreScale);
        if (cameraFeed != null)
        {
            cameraFeed.ScopeWaveformMode = SelectedScopeMode;
            cameraFeed.ScopeIreScale = IreScale;
        }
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
        if (cameraFeed is { RenderScopes: true } feed && Waveform.ActualWidth > 0 && Waveform.ActualHeight > 0)
            feed.SetScopeDisplaySize(Waveform.ActualWidth, Waveform.ActualHeight,
                Math.Min(VectorPlot.ActualWidth, VectorPlot.ActualHeight), XamlRoot?.RasterizationScale ?? 1);
        if (session is { RenderScopes: true } active && Waveform.ActualWidth > 0 && Waveform.ActualHeight > 0)
            active.SetScopeDisplaySize(Waveform.ActualWidth, Waveform.ActualHeight,
                Math.Min(VectorPlot.ActualWidth, VectorPlot.ActualHeight), XamlRoot?.RasterizationScale ?? 1);
    }

    private void PaintScope(VideoScopes scopes)
    {
        if (ReferenceEquals(visibleScopes, scopes) || scopes.WaveformMode != SelectedScopeMode || scopes.IreScale != IreScale)
            return;
        InstrumentDeck.PaintVideo(scopes);
        var updateAxis = visibleScopes?.LumaScaleBits != scopes.LumaScaleBits;
        visibleScopes = scopes;
        if (updateAxis)
            RefreshScopeAxis();
    }

    private void RefreshScopeAxis()
    {
        var axis = new VideoScopeAxis(SelectedScopeMode, IreScale, visibleScopes?.LumaScaleBits);
        LumaCard.RenderAxis(axis, StudioLabels.Culture);
        bool parade = SelectedScopeMode == VideoScopeWaveformMode.RgbParade;
        LumaCard.LumaHeading.Text = StudioLabels.Get(parade ? "RgbParadeHeading" : "LumaHeading");
        LumaCard.LumaScaleDescription.Text = visibleScopes is { } scopes
            ? $"{scopes.InputBits}-bit" : "—";
        AutomationProperties.SetName(Waveform, LumaCard.LumaHeading.Text);
        CaptureRack.Studio.StudioNavigation.ApplySegmentState(this, LumaCard.ScopeLumaBtn, !parade);
        CaptureRack.Studio.StudioNavigation.ApplySegmentState(this, LumaCard.ScopeParadeBtn, parade);
        CaptureRack.Studio.StudioNavigation.ApplySegmentState(this, LumaCard.ScopeScaleCodeBtn, !IreScale);
        CaptureRack.Studio.StudioNavigation.ApplySegmentState(this, LumaCard.ScopeScaleIreBtn, IreScale);
    }
}
