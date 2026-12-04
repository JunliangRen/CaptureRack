using CaptureRack.Audio;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.Video;
using System.Diagnostics;
using System.Numerics;
using CaptureRack.DeckLink;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private enum ScopeLumaScaleMode { Code, Ire }

    private IReadOnlyList<CaptureEvent>? visibleEvents;
    private long visibleSignalLossCount;
    private TimeSpan visibleSignalLossDuration;
    private VideoScopes? visibleScopes;
    private StereoLevels? visibleAudio;
    private VideoScopeWaveformMode scopeWaveformMode = VideoScopeWaveformMode.Luma;
    private ScopeLumaScaleMode scopeLumaScale = ScopeLumaScaleMode.Code;

    private long nextMonitorFrame;
    private static readonly long MonitorFrameTicks = (long)Math.Round(Stopwatch.Frequency / 60d);
    private static readonly long RenderToleranceTicks = Stopwatch.Frequency / 1000;

    private void RefreshMonitoringTheme()
    {
        RenderEvents();
        RenderLumaRange(visibleScopes);
        PaintSpectrumScale(visibleAudio?.SpectrumFloorDbfs);
    }

    private void StartPreviewClock()
    {
        nextMonitorFrame = 0;
        CompositionTarget.Rendering += RenderMonitorFrame;
        previewTimer.Start();
    }

    private void StopPreviewClock()
    {
        CompositionTarget.Rendering -= RenderMonitorFrame;
        previewTimer.Stop();
    }

    private void RenderMonitorFrame(object? sender, object args)
    {
        if (!FullscreenRenderPolicy.ShouldUpdateMainWindowMeters(PauseMainWindowRendering))
        {
            if (preview is { } feed && feed.RenderScopes)
                feed.RenderScopes = false;
            return;
        }

        if (!MonitorFrameDue(ref nextMonitorFrame)) return;

        ShowVideoScopes();
        ShowAudioMonitoring(LiveMediaSource is { } media ? media.ReadAudioLevels() : previewRecorder?.ReadAudioLevels());
        UpdateMeterBallistics();
    }

    private static bool MonitorFrameDue(ref long next)
    {
        long now = Stopwatch.GetTimestamp();
        if (now + RenderToleranceTicks < next) return false;
        next = now - next >= MonitorFrameTicks ? now + MonitorFrameTicks : next + MonitorFrameTicks;
        return true;
    }

    private void ResetMonitoring()
    {
        visibleEvents = null;
        visibleSignalLossCount = 0;
        visibleSignalLossDuration = TimeSpan.Zero;
        visibleAudio = null;
        visibleScopes = null;

        EventsBody.Show(null, L, settingsCulture);
        ScopeStatus.Text = L("ScopeWaiting");
        WaveformPlot.Source = null;
        RenderScopeScaleAxis(null);
        LumaScaleDescription.Text = L("LumaWaiting");
        AutomationProperties.SetName(WaveformPlot, L("LumaHeading"));
        VectorPlot.Source = null;
        SpectrumBody.Clear();
        StereoMeter.Reset();
        ResetAudioMonitorRoute();
        UpdateSecondaryInstrumentHeader(GetDisplayedSecondaryInstrument());
    }

    private void ShowMonitoring(CaptureStats stats)
    {
        visibleSignalLossCount = stats.VideoSignalLossCount;
        visibleSignalLossDuration = stats.VideoSignalLossDuration;
        RenderLumaRange(visibleScopes);
        if (!ReferenceEquals(visibleEvents, stats.Events))
        {
            visibleEvents = stats.Events;
            RenderEvents();
        }
        else if (GetDisplayedSecondaryInstrument() == SplitSecondaryInstrument.Events)
        {
            UpdateSecondaryInstrumentHeader(SplitSecondaryInstrument.Events);
        }

    }

    private void ShowAudioMonitoring(StereoLevels? audio)
    {
        if (audio is null || ReferenceEquals(visibleAudio, audio))
            return;

        var previous = visibleAudio;
        var effectiveRoute = audioMonitorRoute.ClampForChannels(audio.ChannelCount);
        if (audioMonitorRoute != effectiveRoute || audio.MonitorRoute != effectiveRoute)
        {
            audioMonitorRoute = effectiveRoute;
            previewRecorder?.SetAudioMonitorRoute(effectiveRoute);
            LiveMediaSource?.SetAudioMonitorRoute(effectiveRoute);
        }

        visibleAudio = audio;
        StereoMeter.UpdateLevels(audio, settingsCulture, effectiveRoute);
        monitorOptionsBar.UpdateAudioMonitorRoute(
            audio.ChannelCount,
            audio.ChannelLayout,
            effectiveRoute,
            StereoMeter.ActivePairMask);
        if (previous?.SampleRate != audio.SampleRate || previous?.SampleBits != audio.SampleBits ||
            previous.SpectrumFloorDbfs != audio.SpectrumFloorDbfs ||
            previous.ChannelCount != audio.ChannelCount ||
            previous.MonitorRoute != effectiveRoute)
            RenderSpectrumLabels(audio);
        if (audio.Spectrum is { } spectrum && SpectrumBody.Visibility == Visibility.Visible &&
            EffectiveWorkspaceLayout is WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Spectrum)
            PaintSpectrum(spectrum, audio.SpectrumFloorDbfs);
    }

    private void ScopeWaveformMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
            return;

        scopeWaveformMode = tag == "RgbParade" ? VideoScopeWaveformMode.RgbParade : VideoScopeWaveformMode.Luma;
        if (preview is { } feed)
            feed.ScopeWaveformMode = scopeWaveformMode;
        UpdateScopeModeButtons();
        if (visibleScopes is { } scopes)
            RenderScopeLabels(scopes);
        SettingsChanged();
    }

    private void ScopeLumaScale_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
            return;

        scopeLumaScale = tag == "Ire" ? ScopeLumaScaleMode.Ire : ScopeLumaScaleMode.Code;
        if (preview is { } feed)
            feed.ScopeIreScale = scopeLumaScale == ScopeLumaScaleMode.Ire;
        UpdateScopeModeButtons();
        if (visibleScopes is { } scopes)
            RenderScopeLabels(scopes);
        else
            RenderScopeScaleAxis(null);
        SettingsChanged();
    }

    private void UpdateScopeModeButtons() =>
        LumaCard.SelectScale(scopeWaveformMode, scopeLumaScale == ScopeLumaScaleMode.Ire, L);

    private void RenderEvents()
    {
        EventsBody.Show(visibleEvents, L, settingsCulture);
        if (GetDisplayedSecondaryInstrument() == SplitSecondaryInstrument.Events)
            UpdateSecondaryInstrumentHeader(SplitSecondaryInstrument.Events);
    }

    private void RenderSpectrumLabels(StereoLevels audio)
    {
        SpectrumBody.SetScale(audio.SampleRate, audio.SpectrumFloorDbfs, settingsCulture);
        if (GetDisplayedSecondaryInstrument() == SplitSecondaryInstrument.Spectrum)
            UpdateSecondaryInstrumentHeader(SplitSecondaryInstrument.Spectrum);
    }

    private void UpdateMeterBallistics() => StereoMeter.StepBallistics();

    private SplitSecondaryInstrument GetDisplayedSecondaryInstrument() =>
        ActivePresentation.Arrange(workspaceLayout, splitSecondary).SelectedInstrument;

    private void UpdateSecondaryInstrumentHeader(SplitSecondaryInstrument instrument)
    {
        InstrumentDeck.SetPanelTitle(instrument, L);
        switch (instrument)
        {
            case SplitSecondaryInstrument.Vector:
                SecondaryInstrumentSubtitle.Text = L("VectorAxes");
                break;
            case SplitSecondaryInstrument.Spectrum:
                if (visibleAudio is { } audio)
                {
                    var route = audioMonitorRoute.ClampForChannels(audio.ChannelCount);
                    var routeSuffix = audio.ChannelCount > 2
                        ? route.Mode == AudioMonitorMode.Downmix
                            ? $" · {L("AudioMonitorDownmixShort")}"
                            : $" · Ch {AudioChannelLayoutHelper.PairCompactLabel(route.PairIndex, audio.ChannelCount)}"
                        : "";
                    SecondaryInstrumentSubtitle.Text = $"{audio.SampleBits}-bit · {audio.SampleRate / 1000d:0.##} kHz{routeSuffix}";
                }
                else
                {
                    SecondaryInstrumentSubtitle.Text = "";
                }
                break;
            case SplitSecondaryInstrument.Events:
                SecondaryInstrumentSubtitle.Text = visibleSignalLossCount > 0 || visibleSignalLossDuration > TimeSpan.Zero
                    ? LocalFormat("VideoLockSummary", visibleSignalLossCount, visibleSignalLossDuration.TotalSeconds)
                    : visibleEvents is { Count: > 0 } ? LocalFormat("EventsCountBadge", visibleEvents.Count) : "";
                break;
        }
    }

    private void RefreshLocalizedMonitoring()
    {
        UpdateScopeModeButtons();
        RenderEvents();
        if (visibleScopes is { } scopes)
            RenderScopeLabels(scopes);
        else
        {
            ScopeStatus.Text = L("ScopeWaiting");
            RenderScopeScaleAxis(null);
            LumaScaleDescription.Text = L("LumaWaiting");
            AutomationProperties.SetName(WaveformPlot, L("LumaHeading"));
        }
        StereoMeter.ApplyLanguage(L, settingsCulture);
        if (visibleAudio is { } audio)
            RenderSpectrumLabels(audio);
        UpdateSecondaryInstrumentHeader(GetDisplayedSecondaryInstrument());
    }


    private void ShowVideoScopes()
    {
        if (preview is not { } feed)
            return;

        feed.RenderScopes = FullscreenRenderPolicy.ShouldRenderVideoScopes(
            PauseMainWindowRendering,
            EffectiveWorkspaceLayout is WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Scopes);
        if (!feed.RenderScopes)
            return;

        var scale = RootShell.XamlRoot?.RasterizationScale ?? 1;
        var waveformVisible = WaveformPlot.ActualWidth > 0 && WaveformPlot.ActualHeight > 0;
        var vectorSide = Math.Min(VectorPlot.ActualWidth, VectorPlot.ActualHeight);
        if (waveformVisible || vectorSide > 0)
        {
            feed.SetScopeDisplaySize(waveformVisible ? WaveformPlot.ActualWidth : VideoScopes.WaveformWidth / scale,
                waveformVisible ? WaveformPlot.ActualHeight : VideoScopes.WaveformHeight / scale,
                vectorSide > 0 ? vectorSide : VideoScopes.VectorSize / scale, scale);
        }
        feed.VisitScopes(PaintVideoScopes);
    }

    private void PaintVideoScopes(VideoScopes scopes)
    {
        if (ReferenceEquals(visibleScopes, scopes))
            return;

        if (visibleScopes?.LumaScaleBits != scopes.LumaScaleBits ||
            visibleScopes?.InputBits != scopes.InputBits ||
            visibleScopes?.NoInput != scopes.NoInput ||
            visibleScopes?.WaveformMode != scopes.WaveformMode)
            RenderScopeLabels(scopes);

        visibleScopes = scopes;
        RenderLumaRange(scopes);
        InstrumentDeck.PaintVideo(scopes);
    }

    private TextBlock LumaScaleDescription => LumaCard.LumaScaleDescription;
    private TextBlock ScopeStatus => LumaCard.ScopeStatus;
    private Image WaveformPlot => LumaCard.WaveformPlot;

    private Image VectorPlot => VectorBody.VectorPlot;
    private TextBlock VectorAxes => VectorBody.VectorAxes;

    private void RenderScopeScaleAxis(VideoScopes? scopes) =>
        LumaCard.RenderAxis(new VideoScopeAxis(scopeWaveformMode, scopeLumaScale == ScopeLumaScaleMode.Ire, scopes?.LumaScaleBits), settingsCulture);

    private void RenderScopeLabels(VideoScopes scopes)
    {
        LumaCard.ShowScale(new VideoScopeAxis(scopeWaveformMode, scopeLumaScale == ScopeLumaScaleMode.Ire,
            scopes.LumaScaleBits), scopes.InputBits, L, settingsCulture);
        RenderLumaRange(scopes);
    }

    private void RenderLumaRange(VideoScopes? scopes) =>
        LumaCard.ShowRange(scopes, displayedStats?.Signal == VideoSignal.NoInput, L, settingsCulture);

    private void SpectrumPlot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsRfActive && ShowRfPcmSpectrum) { RenderRfAudio(); return; }
        if (IsRfActive && displayedRfMeasurement is { } reading)
        {
            PaintRfSpectrum(reading);
            return;
        }
        PaintSpectrumScale(visibleAudio?.SpectrumFloorDbfs);
        if (visibleAudio is { Spectrum: { } spectrum } audio)
            PaintSpectrum(spectrum, audio.SpectrumFloorDbfs, force: true);
    }

    private void PaintSpectrumScale(double? floor) => SpectrumBody.PaintScale(floor, settingsCulture);
    private void PaintSpectrum(IReadOnlyList<float> bins, double floor, bool force = false) =>
        SpectrumBody.Paint(bins, floor, force);
}
