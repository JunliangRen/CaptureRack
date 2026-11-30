#if REALTIME_RF
using VHSDecode.Preview;
#endif
using CaptureRack.Monitoring.Video;
using CaptureRack.Audio;
using CaptureRack.Core;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private readonly Views.RfInspectorView rfInspector = new();
    private bool rfFileSound = true;
    private bool IsRfHifiFile => IsRfActive && rfInspector.PreviewOptions.PreviewType == RfPreviewType.VhsHifi;
    private bool RfHasAudio => IsRfActive && rfInspector.PreviewOptions.HasAudio;
    private bool RfHasVideoOutput => IsRfActive && rfInspector.PreviewOptions.PreviewType.HasPicture();
    private string RfErrorMessage(Exception ex) => ex is DomesdayIdentityException identity ? identity.Localize(L) : ex.Message;
    private bool IsRfActive => activeModule.Descriptor.Category == CaptureBackendCategory.SignalCapture;
    private readonly RfCaptureSession rfSession = new();
    private Task? rfPreviewTask;
    private bool rfWriterActive;
    private bool rfSpectrumPcm;
    private int pendingFieldStepDirection;
    private int rfQcPendingCount;
    private RfMeasurement? latestRfMeasurement;
    private RfMeasurement? displayedRfMeasurement;
    private RfRecording? measuredSource;
    private readonly RfFftAnalyzer rfFftAnalyzer = new();
    private RfFftFrame? heldRfFileSpectrum;
    private RfMeasurement? latestRfFileSpectrumWindow;
    private long lastRfFftRequest;
    private long lastScopeFftSequence = -1;
    private long lastInstrumentFftSequence = -1;
    private long lastRfTracePaint;
    private long lastRfPositionPaint;
    private bool rfSeekPointerPressed;
    private int rfInspectionRenderVersion;
    private CancellationTokenSource? pausedRfRead;
    private CancellationTokenSource? rfFileProbe;
    private readonly SemaphoreSlim pausedRfReaderSlot = new(1);
    private RfPlaybackFile? lastRfOnlyFile;
    private RfFilePlaybackSegment? pausedRfSegment;

    private bool rfPreviewReady;

    private RfPreviewAudio? rfAudio;
#if REALTIME_RF
    private PreviewLockStatus? rfLocks;
#endif
    private RfPreviewType? meterPreviewType;
    private long displayedAudioGeneration = -1;
    private bool renderingRfFrames;
    private long nextRfFrame;
    private RfMeasurement? pendingRfInstruments;
    private readonly System.Threading.Lock rfInstrumentGate = new();

    private void ReportRfMeasurement(RfMeasurement reading)
    {
        Volatile.Write(ref latestRfMeasurement, reading);
        lock (rfInstrumentGate)
        {
            // The scope uses the newest trace, while the meter includes every peak since the last paint.
            pendingRfInstruments = reading.IncludePeaksSince(pendingRfInstruments);
        }
    }

    private void ClearRfMeasurements()
    {
        lock (rfInstrumentGate) pendingRfInstruments = null;
        Volatile.Write(ref latestRfFileSpectrumWindow, null);
        Interlocked.Exchange(ref latestRfMeasurement, null);
        displayedRfMeasurement = null;
        lastRfStatusPaint = 0;
        lastRfPositionPaint = 0;
        lastRfTracePaint = 0;
        lastRfStatusClips = 0;
        if (recentRfClip)
        {
            recentRfClip = false;
            QuickSourceDot.Fill = ThemeBrush(ResolveRfDotBrushKey());
        }
        ResetRfSpectrum(clearScope: true);
        RfTraceA.Points.Clear();
        RfTraceB.Points.Clear();
        RfMeterA.Reset();
        RfMeterB.Reset();
    }

    private void PaintPendingRfInstruments(bool deferMeterPaint = false)
    {
        RfMeasurement? reading;
        lock (rfInstrumentGate)
        {
            reading = pendingRfInstruments;
            pendingRfInstruments = null;
        }
        if (reading is not null) PaintRfInstruments(reading, deferMeterPaint);
        PaintCompletedRfSpectrum();
    }
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer rfSeekDebounce;

    private void ApplyRfLanguage()
    {
        rfInspector.Bind(L);
        RfHeading.Text = L("RfWaveform");
        RfScopeAdcItem.Content = L("RfScopeAdc");
        RfScopeHeadSwitchItem.Content = L("RfScopeHeadSwitch");
        var scopeIdx = RfScopeSource.SelectedIndex;
        if (scopeIdx >= 0)
        {
            RfScopeSource.SelectedIndex = -1;
            RfScopeSource.SelectedIndex = scopeIdx;
        }
        RfMeterA.ApplyLanguage(L, settingsCulture);
        RfMeterB.ApplyLanguage(L, settingsCulture);
        ScopeFft.IdleText = L("ScopeWaiting");
        InstrumentFft.IdleText = L("ScopeWaiting");
        ToolTipService.SetToolTip(RfStepBack, L("RfStepPrevTooltip"));
        ToolTipService.SetToolTip(RfStepForward, L("RfStepNextTooltip"));
        ToolTipService.SetToolTip(RfFieldBusyRing, L("RfSearchingField"));
        ToolTipService.SetToolTip(RfFieldHoldButton, L("RfFieldHoldResetTooltip"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RfStepBack, L("RfStepPrevTooltip"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RfStepForward, L("RfStepNextTooltip"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RfFieldHoldButton, L("RfFieldHoldResetTooltip"));
        if (IsRfActive)
            UpdateRfPlaybackBar(rfInspector.IsPlayback);
    }

    private string ResolveRfDotBrushKey()
    {
        if (rfSession.RecordingActive)
            return "StudioRecBrush";
        if (rfSession.PreviewActive)
        {
            return recentRfClip ? "StudioCautionBrush" : "StudioSignalLockBrush";
        }
        return rfInspector.Ready ? "StudioInfoBrush" : "StudioTextMutedBrush";
    }

    private (string DotKey, string LabelKey, string SoftKey) ResolveRfStageBadge()
    {
        if (rfSession.RecordingActive)
            return ("StudioRecBrush", "RfStatusRecording", "StudioRecSoftBrush");
        if (rfSession.PreviewActive)
        {
            var label = rfInspector.IsPlayback ? "RfStatusPlaying" : "RfStatusPreviewing";
            return ("StudioSignalLockBrush", label, "StudioSignalLockSoftBrush");
        }
        if (rfInspector.IsPlayback && rfInspector.PlaybackFile is not null)
            return ("StudioInfoBrush", "RfStatusPaused", "StudioInfoSoftBrush");
        return ("StudioTextMutedBrush", "Idle", "StudioNeutralPillBrush");
    }

    private void UpdateRfFrameClock()
    {
        var shouldRun = !closing && IsRfActive && (rfSession.PreviewActive || rfSession.RecordingActive) && !PauseMainWindowRendering;
        if (shouldRun == renderingRfFrames) return;
        renderingRfFrames = shouldRun;
        if (shouldRun)
        {
            nextRfFrame = 0;
            CompositionTarget.Rendering += RenderRfFrame;
        }
        else CompositionTarget.Rendering -= RenderRfFrame;
    }

    private void RenderRfFrame(object? sender, object args)
    {
        if (!MonitorFrameDue(ref nextRfFrame)) return;
        PaintPendingRfInstruments(deferMeterPaint: true);
        RfMeterA.StepBallistics();
        if (RfMeterB.Visibility == Visibility.Visible) RfMeterB.StepBallistics();
        if (rfSession.PreviewActive && rfAudio is not null) RenderRfAudio();
    }

    private void UpdateAudioMeterVisibility(double width)
    {
        bool enabled = ActivePresentation.ShowsAudioMeter(width, rfAudioAvailable: rfAudio is not null);
        StereoMeter.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ConfigureRfAudioMeter(bool newSession = false)
    {
        RfPreviewType? type = IsRfActive ? rfInspector.PreviewOptions.PreviewType : null;
        if (newSession || type != meterPreviewType || RfHasAudio != (rfAudio is not null))
        {
            meterPreviewType = type;
            bool supported = RfHasAudio;
            rfAudio = supported ? new RfPreviewAudio(rfInspector.PreviewOptions.AudioTrackLabel) : null;
            displayedAudioGeneration = -1;
            StereoMeter.Reset();
            if (IsRfActive)
            {
                monitorOptionsBar.ApplyCapabilities(ActiveWorkspaceCapabilities, !IsRfHifiFile, false, reserveRfControls: true);
                ApplyPreviewOptionsToUi();
            }
        }
        if (rfAudio is null) StereoMeter.SetPreviewTrackStatus(null);
        else RenderRfAudio();
        for (int i = 2; i <= 4; i++)
            ((ComboBoxItem)RfScopeSource.Items[i]).IsEnabled = RfHasVideoOutput;
        if (!RfHasVideoOutput && RfScopeSource.SelectedIndex is >= 2 and <= 4) RfScopeSource.SelectedIndex = 0;
        UpdateAudioMeterVisibility(lastWindowWidth);
        UpdateRfSpectrumSource();
    }

    private void RenderRfAudio()
    {
        if (rfAudio is null) return;
        bool spectrum = ShowRfPcmSpectrum && InstrumentsHost.Visibility == Visibility.Visible && SpectrumBody.Visibility == Visibility.Visible;
        var audio = rfAudio.ReadForDisplay(spectrum);
        if (audio.Generation != displayedAudioGeneration)
        {
            StereoMeter.Reset();
            displayedAudioGeneration = audio.Generation;
            if (spectrum) ResetRfSpectrum();
        }
        string? status = audio.Locked ? audio.Track : string.IsNullOrEmpty(audio.Track)
            ? L("RfWaitingAudio") : $"{audio.Track} · {L("RfWaitingAudio")}";
        StereoMeter.SetPreviewTrackStatus(status, waiting: !audio.Locked);
        if (audio.Locked && audio.Levels is { } levels) StereoMeter.UpdateLevels(levels, settingsCulture);
        if (spectrum && audio.Levels is { Spectrum: { } bins } pcm)
        {
            if (SpectrumLevelAxis.Children.Count == 0) RenderSpectrumLabels(pcm);
            var subtitle = audio.Track ?? "PCM";
            if (SecondaryInstrumentSubtitle.Text != subtitle) SecondaryInstrumentSubtitle.Text = subtitle;
            PaintSpectrum(bins, pcm.SpectrumFloorDbfs);
        }
        StereoMeter.StepBallistics();
    }

    private void ClearRfVideoScopes()
    {
        visibleScopes = null;
        WaveformPlot.Source = VectorPlot.Source = null;
        RenderScopeScaleAxis(null);
        RenderLumaRange(null);
    }

    private void RfFieldStep_Click(object sender, RoutedEventArgs args)
    {
#if REALTIME_RF
        if (sender is Button button)
            TriggerRfFieldStep(button.Tag as string == "1");
#endif
    }

    private void RfFieldHoldReset_Click(object sender, RoutedEventArgs args)
    {
        if (!rfInspector.PreviewOptions.ExitTemporaryFieldHold())
            return;
        RefreshRfInspection();
        UpdateRfPlaybackBar(rfInspector.IsPlayback);
    }

#if REALTIME_RF
    private void TriggerRfFieldStep(bool forward)
    {
        if (inspectingField || openingPlayback || !rfInspector.IsPlayback)
            return;
        if (rfSession.PreviewActive)
        {
            if (heldDecoder is not null || RfHasVideoOutput)
            {
                pendingFieldStepDirection = forward ? 1 : -1;
                rfSession.StopPreview();
            }
            return;
        }
        StepRfFieldAsync(forward);
    }

    private async void StepRfFieldAsync(bool forward)
    {
        if (inspectingField || rfSession.PreviewActive || heldDecoder is not { } renderer ||
            heldPair is not { } pair || rfInspector.PlaybackFile is not { } file) return;
        int mode = rfInspector.PreviewOptions.FieldMode;
        var current = mode == 2 ? pair.Top : mode == 3 ? pair.Bottom : pair.First;
        PreviewField? selected;
        if (forward && ReferenceEquals(current, pair.First)) selected = pair.Second;
        else if (!forward && ReferenceEquals(current, pair.Second)) selected = pair.First;
        else
        {
            inspectingField = true;
            UpdateControls();
            try
            {
                var ffmpeg = file.ContainerRate > 0 ? QcReports.FindTools().FfmpegPath : null;
                var found = await Task.Run(() => FindAdjacentPair(file, renderer.Options, current, forward, ffmpeg));
                if (found is null || heldDecoder != renderer || rfSession.PreviewActive || closing) return;
                pair = heldPair = found;
                selected = forward ? pair.First : pair.Second;
            }
            catch (Exception ex) { SetStatus("PreviewFailed", () => RfErrorMessage(ex), InfoBarSeverity.Error); return; }
            finally { inspectingField = false; UpdateControls(); }
        }
        playbackPosition = Math.Clamp((long)Math.Round(selected.Timestamp.TotalSeconds * file.Rate), 0, file.Samples);
        rfInspector.PreviewOptions.EnterTemporaryFieldHold(selected.IsTopField ? 2 : 3);
        RefreshRfInspection();
        UpdateRfPlaybackBar(true);
    }

    private static RfPreviewDecoder.FieldPair? FindAdjacentPair(RfPlaybackFile file, RealtimePreviewOptions options,
        PreviewField current, bool forward, string? ffmpeg)
    {
        // Start before the target so sync, the colour PLL and the resampler can settle.
        double t = current.Timestamp.TotalSeconds, period = 1 / current.FieldsPerSecond;
        long start = Math.Max(0, (long)((t - 0.6) * file.Rate));
        using var stop = new CancellationTokenSource();
        PreviewField? previous = null;
        RfPreviewDecoder.FieldPair? best = null;
        var trigger = options.SourceFormat is PreviewSourceFormat.Cvbs or PreviewSourceFormat.LaserDisc ? null : new RfSwitchTrigger();
        using var session = new RealtimePreviewSession(options with { AudioTrack = PreviewAudioTrack.None }, field =>
        {
            if (previous is { } first && first.IsTopField != field.IsTopField &&
                Math.Abs((field.Timestamp-first.Timestamp).TotalSeconds / period - 1) < 0.45)
            {
                if (forward && first.Timestamp.TotalSeconds > t + period*0.5 ||
                    !forward && field.Timestamp.TotalSeconds < t - period*0.5)
                    best = new(first, field, trigger?.Find(first.Timestamp, file.Rate));
            }
            previous = field;
            if (forward && best is not null || !forward && field.Timestamp.TotalSeconds >= t) stop.Cancel();
        });
        try
        {
            file.Play(start, ffmpeg, _ => { }, (bytes, length, first) =>
            {
                if (first > (t + 0.6) * file.Rate) { stop.Cancel(); return; }
                var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, length));
                trigger?.Add(samples, first);
                session.Process(samples, first, stop.Token);
            }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        return best;
    }
#endif

    private bool CanStepRfField
    {
        get
        {
#if REALTIME_RF
            bool held = heldDecoder is not null && heldPair is not null && !rfSession.PreviewActive && rfInspector.IsPlayback;
#else
            bool held = false;
#endif
            return held && !inspectingField && !openingPlayback;
        }
    }

    private bool CanPauseAndStepRfField =>
        rfInspector.IsPlayback && rfSession.PreviewActive && RfHasVideoOutput && !inspectingField && !openingPlayback;

    private void UpdateFieldButtons()
    {
        bool canStep = CanStepRfField;
        RfStepBack.IsEnabled = RfStepForward.IsEnabled = canStep || CanPauseAndStepRfField;
        RfFieldBusyRing.IsActive = inspectingField;
        RfFieldBusyRing.Visibility = inspectingField ? Visibility.Visible : Visibility.Collapsed;
        bool showFieldHold = rfInspector.PreviewOptions.IsTemporaryFieldHold && !rfSession.PreviewActive && rfInspector.IsPlayback && canStep;
        RfFieldHoldButton.Visibility = showFieldHold ? Visibility.Visible : Visibility.Collapsed;
        if (showFieldHold)
            RfFieldHoldLabel.Text = L(rfInspector.PreviewOptions.FieldMode == 2 ? "RfFieldTop" : "RfFieldBottom");
    }

    private void DiscardRfInspection()
    {
        if (!IsRfActive)
        {
            pausedRfRead?.Cancel();
            lastRfOnlyFile = null;
            pausedRfSegment = null;
        }
        rfInspectionRenderVersion++;
#if REALTIME_RF
        bool hadPicture = heldPair is not null;
        heldPair = null;
        heldDecoder = null;
        if (hadPicture) { ResetPreview(null); ClearRfVideoScopes(); }
#endif
        rfInspector.PreviewOptions.ExitTemporaryFieldHold();
        if (RfScopeValue is null) return;
        if (RfScopeSource.SelectedIndex != 5) RfScopeValue.Text = "";
        if (RfScopeSource.SelectedIndex is > 0 and <= 4) RfTraceA.Points.Clear();
        UpdateFieldButtons();
    }

    private void RefreshRfInspection()
    {
#if REALTIME_RF
        if (heldDecoder is not { } renderer || heldPair is not { } pair || rfSession.PreviewActive) return;
        int version = ++rfInspectionRenderVersion;
        int fieldMode = rfInspector.PreviewOptions.FieldMode;
        bool fullRaster = rfInspector.PreviewOptions.FullRaster;
        var waveformMode = scopeWaveformMode;
        bool ireScale = scopeLumaScale == ScopeLumaScaleMode.Ire;
        var deinterlace = previewDeinterlace;
        _ = RefreshRfInspectionAsync(version, renderer, pair, fieldMode, fullRaster, waveformMode, ireScale, deinterlace);
#else
        UpdateFieldButtons();
#endif
    }

#if REALTIME_RF
    private async Task RefreshRfInspectionAsync(int version, RfPreviewDecoder renderer, RfPreviewDecoder.FieldPair pair,
        int fieldMode, bool fullRaster, DeckLink.VideoScopeWaveformMode waveformMode, bool ireScale,
        DeckLink.PreviewDeinterlaceMode deinterlace)
    {
        try
        {
            await Task.Run(() =>
            {
                renderer.FieldMode = fieldMode;
                renderer.FullRaster = fullRaster;
                renderer.ScopeFeed.ScopeWaveformMode = waveformMode;
                renderer.ScopeFeed.ScopeIreScale = ireScale;
                renderer.ScopeFeed.DeinterlaceMode = deinterlace;
                renderer.ScopeFeed.RenderScopes = true;
                renderer.RenderPair(pair);
            });
        }
        catch (Exception ex) when (IsSessionError(ex))
        {
            if (!closing && version == rfInspectionRenderVersion)
                SetStatus("PreviewFailed", () => RfErrorMessage(ex), InfoBarSeverity.Error);
            return;
        }
        if (closing || version != rfInspectionRenderVersion || rfSession.PreviewActive ||
            !ReferenceEquals(heldDecoder, renderer) || !ReferenceEquals(heldPair, pair))
            return;
        previewFrame = null;
        PresentPreview(renderer.ScopeFeed);
        renderer.ScopeFeed.VisitScopes(PaintVideoScopes);
        PaintSignalScope(pair, force: true);
        UpdateFieldButtons();
    }
#endif

    private void RfScope_Changed(object sender, SelectionChangedEventArgs args) => RefreshSignalScope();

    private void RefreshSignalScope()
    {
        if (RfScopeValue is null || RfTraceA is null || RfTraceB is null || RfScaleLow is null) return;
        int mode = RfScopeSource.SelectedIndex;
        RfTraceA.Points.Clear();
        RfTraceB.Points.Clear();
        RfScopeValue.Text = "";
        RfLegendPanel.Visibility = mode == 0 && RfMeterB.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        bool fft = mode == 5;
        RfHeading.Text = fft ? "RF FFT" : L("RfWaveform");
        ScopeFft.Visibility = fft ? Visibility.Visible : Visibility.Collapsed;
        RfScopeAxisGrid.Visibility = fft ? Visibility.Collapsed : Visibility.Visible;
        RfScopeViewbox.Visibility = fft ? Visibility.Collapsed : Visibility.Visible;
        if (fft)
        {
            if (displayedRfMeasurement is { } reading) PaintRfSpectrum(reading, force: true);
            return;
        }
        RfScaleMiddle.Text = "0";
        RfScaleHigh.Text = mode switch { 2 => "+120", 3 or 4 => "+1", _ => "+FS" };
        RfScaleLow.Text = mode switch { 2 => "−120", 3 or 4 => "−1", _ => "−FS" };
#if REALTIME_RF
        if (heldPair is { } pair) PaintSignalScope(pair, force: true);
#endif
        if (mode == 0 && displayedRfMeasurement is { } measurement)
        {
            RfTraceA.Points = RfAdcTrace(measurement.A, measurement.FullScale);
            if (measurement.B is { } b) RfTraceB.Points = RfAdcTrace(b, measurement.FullScale);
        }
    }

#if REALTIME_RF

    private void PaintSignalScope(RfPreviewDecoder.FieldPair pair, bool force = false, bool firstField = false)
    {
        int mode = RfScopeSource.SelectedIndex;
        if (mode is <= 0 or > 4 || !force && RfStage.Visibility != Visibility.Visible) return;
        var points = new PointCollection();
        if (mode is >= 2 and <= 4)
        {
            int component = mode - 2;
            var field = rfInspector.PreviewOptions.FieldMode switch { 2 => pair.Top, 3 => pair.Bottom, _ => firstField ? pair.First : pair.Second };
            var rect = rfInspector.PreviewOptions.FullRaster ? field.RasterRect : field.ActiveVideoRect;
            var signal = field.SignalYuv.Span;
            if (!signal.IsEmpty && rect.Width > 0 && rect.Height > 0)
            {
                int row = (rect.Y + rect.Height / 2) * field.Width + rect.X;
                double scale = component == 0 ? 64.0 : 4096.0;
                double low = double.PositiveInfinity, high = double.NegativeInfinity;
                for (int x = 0; x < rect.Width; x++)
                {
                    double value = signal[(row + x) * 3 + component] / scale;
                    low = Math.Min(low, value);
                    high = Math.Max(high, value);
                    points.Add(new Point(x * 255d / Math.Max(1, rect.Width - 1),
                        Math.Clamp(50 - 50 * value / (component == 0 ? 120 : 1), 0, 100)));
                }
                RfScopeValue.Text = $"{low:0.##} … {high:0.##}" + (component == 0 ? " IRE" : "");
                RfScopeValue.Foreground = ThemeBrush("StudioTextSecondaryBrush");
            }
            RfTraceA.Points = points;
            return;
        }
        if (pair.SwitchTrace is not { } trace)
        {
            RfTraceA.Points.Clear();
            RfScopeValue.Text = L("RfHeadSwitchNone");
            RfScopeValue.Foreground = ThemeBrush("StudioTextMutedBrush");
            return;
        }
        for (int i = 0; i < trace.Length; i++) points.Add(new Point(i, 50 - trace[i] * 49.0 / 32768));
        RfScopeValue.Text = L("RfHeadSwitchLocked");
        RfScopeValue.Foreground = ThemeBrush("StudioSignalLockBrush");
        RfTraceA.Points = points;
    }
#endif

    private static PointCollection RfAdcTrace(RfLevels levels, int fullScale)
    {
        var points = new PointCollection();
        for (int i = 0; i < Math.Min(256, levels.Trace.Length); i++) points.Add(new Point(i, 50 - 49d * levels.Trace[i] / fullScale));
        return points;
    }

    private void ResetRfMonitor()
    {
        ClearRfMeasurements();
        var isIq = rfInspector.IsPlayback ? rfInspector.PlaybackFile?.IsIq == true : rfInspector.Selection?.Rtl is not null;
        RfMeterB.Visibility = isIq ? Visibility.Visible : Visibility.Collapsed;
        RfLegendPanel.Visibility = isIq && RfScopeSource.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        RfLegendALabel.Text = isIq ? "I" : "ADC";
        RfLegendBPanel.Visibility = isIq ? Visibility.Visible : Visibility.Collapsed;
        RfReading.Text = RfFile.Text = "";
        rfInspector.SetTelemetry("", null);
    }

    private PreviewRaster? rfGuide;

#if REALTIME_RF
    private RfPreviewDecoder? heldDecoder;
    private RfPreviewDecoder.FieldPair? heldPair;
    private bool inspectingField;
#else
    private const bool inspectingField = false;
#endif
    private long playbackPosition;
    private bool updatingSeek;
    private bool openingPlayback;
    private bool rfWasPlayback;
    private CancellationTokenSource? playbackSegment;
    private int seekVersion;

    private void UpdateRfPlaybackBar(bool visible)
    {
        RfPlaybackBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;
        var file = rfInspector.PlaybackFile;
        rfInspector.UpdatePlaybackPicker(openingPlayback, CanOpenRfPlayback);

        var playing = rfSession.PreviewActive;
        RfPlayPauseIcon.Glyph = playing ? "\uE769" : "\uE768";
        RfPlayPauseButton.IsEnabled = workspaceCommands.PreviewOrPlayback.Enabled;
        RfPlayPauseLabel.Text = L(playing ? "RfPause" : "RfPlay");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RfPlayPauseButton, RfPlayPauseLabel.Text);

        RfSeek.IsEnabled = file is not null && !openingPlayback && !inspectingField;
        UpdateFieldButtons();
        RfPlaybackName.Text = file is null ? L("RfPlaybackDropHint") : Path.GetFileName(file.Path);
        RfPlaybackName.Foreground = ThemeBrush(file is null ? "StudioTextSecondaryBrush" : "StudioTextPrimaryBrush");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RfSeek, L("RfPlayback"));
        UpdateRfPlaybackPosition(file, force: true);
        if (previewFullscreen)
            SyncFullscreenPreviewWindow();
    }

    private void UpdateRfPlaybackPosition(RfPlaybackFile? file, bool force = false)
    {
        double max = file is null ? 1 : (double)file.Samples / file.Rate;
        double value = file is null ? 0 : (double)playbackPosition / file.Rate;
        updatingSeek = true;
        try
        {
            if (RfSeek.Maximum != max)
                RfSeek.Maximum = max;
            if (force || (!rfSeekPointerPressed && !rfSeekDebounce.IsRunning && Math.Abs(RfSeek.Value - value) >= 0.01))
                RfSeek.Value = value;
        }
        finally { updatingSeek = false; }
        var timeText = file is null ? "--:--:--.- / --:--:--.-" : $"{RfPlaybackFile.FormatPlaybackTime(RfSeek.Value)} / {RfPlaybackFile.FormatPlaybackTime(max)}";
        if (RfPlaybackTime.Text != timeText)
            RfPlaybackTime.Text = timeText;
        if (previewFullscreen && !recordingClock.IsRunning)
            fullscreenWindow?.UpdateClockText(timeText);
    }

    private void InitializeRfSeekInput()
    {
        Closed += (_, _) =>
        {
            rfFileProbe?.Cancel();
            pausedRfRead?.Cancel();
        };
        rfInspector.Changed += () =>
        {
            if (!settingsReady || closing || !IsRfActive) return;
            var file = rfInspector.IsPlayback && rfInspector.PreviewOptions.PreviewType == RfPreviewType.RfOnly
                ? rfInspector.PlaybackFile : null;
            if (ReferenceEquals(lastRfOnlyFile, file)) return;
            lastRfOnlyFile = file;
            pausedRfSegment = null;
            pausedRfRead?.Cancel();
            if (!openingPlayback && !rfSession.PreviewActive && file is not null)
            {
                ClearRfMeasurements();
                _ = InspectPausedRfWindowAsync(file);
            }
        };
        RfSeek.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) =>
        {
            rfSeekPointerPressed = true;
        }), true);
        void EndSeekPointer()
        {
            if (!rfSeekPointerPressed) return;
            rfSeekPointerPressed = false;
            if (rfSeekDebounce.IsRunning)
            {
                rfSeekDebounce.Stop();
                CommitDebouncedRfSeek();
            }
        }
        RfSeek.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => EndSeekPointer()), true);
        RfSeek.AddHandler(UIElement.PointerCaptureLostEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => EndSeekPointer()), true);
        RfSeek.AddHandler(UIElement.PointerCanceledEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => EndSeekPointer()), true);
    }

    private void RfStage_DragOver(object sender, DragEventArgs e)
    {
        var accept = IsRfActive && CanOpenRfPlayback && e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems);
        e.AcceptedOperation = accept ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
        if (accept)
            PreviewMonitorHousing.BorderBrush = ThemeBrush("StudioAccentBrush");
    }

    private void RfStage_DragLeave(object sender, DragEventArgs e)
    {
        PreviewMonitorHousing.BorderBrush = recordingClock.IsRunning
            ? ThemeBrush("StudioRecBrush") : ThemeBrush("StudioMonitorBezelBrush");
    }

    private async void RfStage_Drop(object sender, DragEventArgs e)
    {
        RfStage_DragLeave(sender, e);
        if (!IsRfActive || !CanOpenRfPlayback || !e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            return;
        await HandleRfStorageDropAsync(e);
    }

    private void RfPlaybackBar_DragOver(object sender, DragEventArgs e)
    {
        var accept = CanOpenRfPlayback && e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems);
        e.AcceptedOperation = accept ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
        if (accept)
        {
            RfPlaybackBar.BorderBrush = ThemeBrush("StudioAccentBrush");
            RfPlaybackBar.Background = ThemeBrush("StudioAccentSoftBrush");
        }
    }

    private void RfPlaybackBar_DragLeave(object sender, DragEventArgs e)
    {
        RfPlaybackBar.ClearValue(Border.BorderBrushProperty);
        RfPlaybackBar.ClearValue(Border.BackgroundProperty);
    }

    private async void RfPlaybackBar_Drop(object sender, DragEventArgs e)
    {
        RfPlaybackBar.ClearValue(Border.BorderBrushProperty);
        RfPlaybackBar.ClearValue(Border.BackgroundProperty);
        if (!CanOpenRfPlayback || !e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            return;
        await HandleRfStorageDropAsync(e);
    }

    private async Task HandleRfStorageDropAsync(DragEventArgs e)
    {
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var rfFile = items.OfType<Windows.Storage.StorageFile>().FirstOrDefault(item =>
                RfPlaybackFile.Extensions.Contains(Path.GetExtension(item.Path), StringComparer.OrdinalIgnoreCase));
            if (rfFile is null)
                return;
            await OpenRfPlaybackPathAsync(rfFile.Path);
        }
        catch (Exception ex) { SetStatus("PreviewFailed", () => RfErrorMessage(ex), InfoBarSeverity.Error); }
    }

    private async Task OpenRfPlaybackPathAsync(string path)
    {
        if (!CanOpenRfPlayback)
            return;
        openingPlayback = true;
        UpdateControls();
        try
        {
            await StopRfPreviewIfActiveAsync();
            if (closing || !IsRfActive || !rfInspector.IsPlayback || inspectingField)
                return;
            await LoadRfPlaybackAsync(path);
        }
        catch (Exception ex) { if (!closing) SetStatus("PreviewFailed", () => RfErrorMessage(ex), InfoBarSeverity.Error); }
        finally { openingPlayback = false; if (!closing) UpdateControls(); }
    }

    private async Task StopRfPreviewIfActiveAsync()
    {
        if (!rfSession.PreviewActive && rfPreviewTask is not { IsCompleted: false })
            return;
        pendingFieldStepDirection = 0;
        if (rfSession.PreviewActive)
            rfSession.StopPreview();
        if (rfPreviewTask is { IsCompleted: false } running)
            await running;
    }

    private bool CanHandleRfPlaybackShortcut(bool allowSliderFocus = false)
    {
        if (activePage != ActiveAppPage.Capture || !IsRfActive || !rfInspector.IsPlayback || AnyDropdownOpen())
            return false;
        if (RootShell.XamlRoot is { } root)
        {
            if (VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is not ToolTip))
                return false;
            var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root);
            if (focused is TextBox or NumberBox or RichEditBox or PasswordBox or AutoSuggestBox or ComboBox or ComboBoxItem)
                return false;
            if (!allowSliderFocus && focused is Slider)
                return false;
        }
        return true;
    }

    private void RfPlayPause_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanHandleRfPlaybackShortcut(allowSliderFocus: true) || !workspaceCommands.PreviewOrPlayback.Enabled)
            return;
        if (RootShell.XamlRoot is { } root && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is Button or CheckBox)
            return;
        StartButton_Click(StartButton, new RoutedEventArgs());
        args.Handled = true;
    }

    private void RfStepPrev_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanHandleRfPlaybackShortcut() || !(CanStepRfField || CanPauseAndStepRfField))
            return;
#if REALTIME_RF
        TriggerRfFieldStep(forward: false);
        args.Handled = true;
#endif
    }

    private void RfStepNext_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanHandleRfPlaybackShortcut() || !(CanStepRfField || CanPauseAndStepRfField))
            return;
#if REALTIME_RF
        TriggerRfFieldStep(forward: true);
        args.Handled = true;
#endif
    }

    private void RfOpenFile_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activePage != ActiveAppPage.Capture || !IsRfActive || !CanOpenRfPlayback)
            return;
        OpenRfPlaybackFile();
        args.Handled = true;
    }

    private bool CanOpenRfPlayback => rfInspector.IsPlayback && !inspectingField && !openingPlayback && !rfSession.RecordingActive;

    private async void OpenRfPlaybackFile()
    {
        if (!CanOpenRfPlayback) return;
        openingPlayback = true;
        UpdateControls();
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id) { Title = L("RfOpenFile") };
            foreach (string extension in RfPlaybackFile.Extensions) picker.FileTypeFilter.Add(extension);
            var picked = await picker.PickSingleFileAsync();
            if (picked is null) return;
            await StopRfPreviewIfActiveAsync();
            if (closing || !IsRfActive || !rfInspector.IsPlayback || inspectingField) return;
            await LoadRfPlaybackAsync(picked.Path);
        }
        catch (Exception ex) { if (!closing) SetStatus("PreviewFailed", () => RfErrorMessage(ex), InfoBarSeverity.Error); }
        finally { openingPlayback = false; if (!closing) UpdateControls(); }
    }

    private async Task LoadRfPlaybackAsync(string path)
    {
        using var stop = new CancellationTokenSource();
        rfFileProbe = stop;
        RfPlaybackFile file;
        try
        {
            file = await Task.Run(() =>
            {
                var probe = Path.GetExtension(path).ToLowerInvariant() is ".flac" or ".ldf" ? FfmpegTools.FindTool("ffprobe") : null;
                return RfPlaybackFile.Open(path, probe, stop.Token);
            }, stop.Token);
        }
        finally { rfFileProbe = null; }
        if (closing || !IsRfActive || !rfInspector.IsPlayback) return;
        playbackPosition = 0;
        pausedRfSegment = null;
        DiscardRfInspection();
        rfInspector.SetPlaybackFile(file);
        ResetRfMonitor();
        RfFile.Text = file.Path;
        await InspectPausedRfWindowAsync(file);
    }

    private async Task InspectPausedRfWindowAsync(RfPlaybackFile file)
    {
        pausedRfRead?.Cancel();
        if (closing || rfSession.PreviewActive || !IsRfActive || !rfInspector.IsPlayback ||
            rfInspector.PreviewOptions.PreviewType != RfPreviewType.RfOnly || playbackPosition >= file.Samples)
            return;
        long first = playbackPosition;
        using var stop = new CancellationTokenSource();
        pausedRfRead = stop;
        bool StillCurrent() => !stop.IsCancellationRequested && !closing && !rfSession.PreviewActive &&
            IsRfActive && rfInspector.IsPlayback && ReferenceEquals(file, rfInspector.PlaybackFile) &&
            rfInspector.PreviewOptions.PreviewType == RfPreviewType.RfOnly && playbackPosition == first;
        try
        {
            await pausedRfReaderSlot.WaitAsync(stop.Token);
            try
            {
                bool showFft = RfScopeSource.SelectedIndex == 5 && RfStage.Visibility == Visibility.Visible ||
                    SpectrumBody.Visibility == Visibility.Visible && InstrumentsHost.Visibility == Visibility.Visible;
                var (reading, spectrum) = await Task.Run(() =>
                {
                    var tool = file.ContainerRate == 0 ? null : FfmpegTools.FindTool("ffmpeg");
                    var window = file.ReadWindow(first, tool, stop.Token);
                    var fft = showFft && window is { A.Trace.Length: >= 4 }
                        ? RfFftAnalyzer.Compute(window.A.Trace, window.B?.Trace ?? [], window.FullScale, file.Rate)
                        : null;
                    return (window, fft);
                }, stop.Token);
                if (reading is null || !StillCurrent()) return;
                Volatile.Write(ref latestRfMeasurement, reading);
                RenderRfMeasurement(final: true);
                PaintRfInstruments(reading, paused: true, pausedSpectrum: spectrum);
            }
            finally { pausedRfReaderSlot.Release(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { if (StillCurrent()) SetStatus("PreviewFailed", () => RfErrorMessage(ex), InfoBarSeverity.Error); }
        finally { if (ReferenceEquals(pausedRfRead, stop)) pausedRfRead = null; }
    }

    private void RfSeek_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args)
    {
        if (updatingSeek || !rfInspector.IsPlayback || rfInspector.PlaybackFile is not { } file) return;
        pausedRfSegment = null;
        playbackPosition = Math.Clamp((long)Math.Round(args.NewValue * file.Rate), 0, file.Samples);
        var timeText = $"{RfPlaybackFile.FormatPlaybackTime(args.NewValue)} / {RfPlaybackFile.FormatPlaybackTime(RfSeek.Maximum)}";
        if (RfPlaybackTime.Text != timeText)
            RfPlaybackTime.Text = timeText;
        if (!rfSession.PreviewActive)
        {
            DiscardRfInspection();
            pausedRfRead?.Cancel();
            ClearRfMeasurements();
            RenderCounts(null);
        }
        if (!rfSeekPointerPressed)
        {
            rfSeekDebounce.Stop();
            CommitDebouncedRfSeek();
            return;
        }
        // While dragging the thumb, coalesce rapid updates with a short debounce; releasing commits immediately.
        rfSeekDebounce.Stop();
        rfSeekDebounce.Start();
    }

    private void CommitDebouncedRfSeek()
    {
        if (!rfInspector.IsPlayback || rfInspector.PlaybackFile is not { } file)
            return;
        seekVersion++;
        if (!rfSession.PreviewActive)
        {
            _ = InspectPausedRfWindowAsync(file);
            return;
        }
        if (RfHasAudio && activeAudioMonitor is { } speaker) speaker.Enabled = false;
        playbackSegment?.Cancel();
    }

    private Task StartRfPreviewAsync(RfRecording? request, RfPlaybackFile? file = null)
    {
        var task = PreviewRfAsync(request, file);
        rfPreviewTask = task;
        return task;
    }

    private async Task PreviewRfAsync(RfRecording? request, RfPlaybackFile? file = null)
    {
        pausedRfRead?.Cancel();
        pendingFieldStepDirection = 0;
        bool inspectSeek = false;
        try
        {
            await rfSession.StartPreviewAsync(request, async stop => { inspectSeek = await PresentRfAsync(request, file, stop); });
        }
        catch (Exception ex) { SetStatus("PreviewFailed", () => RfErrorMessage(ex), InfoBarSeverity.Error); }
        finally
        {
            rfPreviewTask = null;
            rfPreviewReady = false;
            UpdateRfFrameClock();
            rfInspector.SetRecording(rfSession.RecordingActive);
            RenderSourceRackList();
            UpdateControls();
            var stepDirection = pendingFieldStepDirection;
            pendingFieldStepDirection = 0;
#if REALTIME_RF
            if (stepDirection != 0 && !closing && !openingPlayback && CanStepRfField)
                StepRfFieldAsync(stepDirection > 0);
#endif
        }
        if (inspectSeek && file is not null && !openingPlayback)
            _ = InspectPausedRfWindowAsync(file);
    }

    private async Task<bool> PresentRfAsync(RfRecording? request, RfPlaybackFile? file, CancellationToken stop)
    {
        if (file is not null && playbackPosition >= file.Samples)
        {
            playbackPosition = 0;
            pausedRfSegment = null;
        }
        int activeSeek = seekVersion;
        bool inspectSeek = false;
        var vga = rfInspector.VgaReader();
        var timer = DispatcherQueue.CreateTimer();
        Action<byte[], int, long>? offer = null;
#if REALTIME_RF
        RfPreviewDecoder? decoder = null;
        Action<bool>? selectDecoder = null;
        Action? onDecoderChanged = null;
        int decoderSwitchVersion = 0;
        Task retiring = Task.CompletedTask;
        bool reachedEnd = false;
        long presented = 0;
        long lastField = 0;
        string? decoderError = null;
#endif
        TimeSpan DesiredTimerInterval() => TimeSpan.FromMilliseconds(
            !rfInspector.PreviewOptions.PreviewType.HasPicture()
                ? 1000d / 60
                : UsesDoubleRatePreview ? 1000d / 90 : 1000d / 60);

        timer.Interval = DesiredTimerInterval();
        timer.Tick += (_, _) =>
        {
            var desiredInterval = DesiredTimerInterval();
            if (timer.Interval != desiredInterval)
                timer.Interval = desiredInterval;
#if REALTIME_RF
            if (decoder is not null)
            {
                rfLocks = decoder.Locks;
                var feed = decoder.ScopeFeed;
                decoder.FullRaster = rfInspector.PreviewOptions.FullRaster;
                decoder.FieldMode = rfInspector.PreviewOptions.FieldMode;
                decoder.MeasureSwitch = rfInspector.IsPlayback || RfScopeSource.SelectedIndex == 1;
                feed.DeinterlaceMode = previewDeinterlace;
                feed.ScopeWaveformMode = scopeWaveformMode;
                feed.ScopeIreScale = scopeLumaScale == ScopeLumaScaleMode.Ire;
                feed.RenderScopes = !PauseMainWindowRendering && EffectiveWorkspaceLayout is WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Scopes;
                PresentPreview(feed);
                if (feed.PresentedSequence != presented)
                {
                    presented = feed.PresentedSequence;
                    if (feed.RenderScopes) feed.VisitScopes(PaintVideoScopes);
                    if (previewFrame?.SourceTag is RfPreviewDecoder.FieldPair pair)
                    {
                        bool firstField = UsesDoubleRatePreview && !ReferenceEquals(heldPair, pair);
                        heldPair = pair;
                        PaintSignalScope(pair, firstField: firstField);
                    }
                    lastField = Environment.TickCount64;
                }
                else if (previewBitmap is not null && Environment.TickCount64 - lastField > 1000)
                {
                    DiscardRfInspection();
                    ResetPreview(null);
                    ClearRfVideoScopes();
                }
            }
            if (decoder?.Error is { } failure && failure != decoderError)
            {
                decoderError = failure;
                SetStatus("PreviewFailed", () => failure, InfoBarSeverity.Error);
            }
#endif
            if (file is null || (activeSeek == seekVersion && !rfSeekDebounce.IsRunning && !rfSeekPointerPressed))
            {
                RenderRfMeasurement();
                if (file is not null && displayedRfMeasurement is { } reading && playbackPosition != reading.Frames)
                {
                    long now = Environment.TickCount64;
                    if (now - lastRfPositionPaint >= 66)
                    {
                        lastRfPositionPaint = now;
                        playbackPosition = reading.Frames;
                        UpdateRfPlaybackPosition(file);
                    }
                }
            }
            if (!rfPreviewReady && displayedRfMeasurement is not null)
            {
                rfPreviewReady = true;
                UpdateControls();
            }
        };
        try
        {
            rfInspector.PreviewOptions.ExitTemporaryFieldHold();
            ConfigureRfAudioMeter(newSession: true);
            if (file is not null && pausedRfSegment is { LastReport: not null } resumed &&
                resumed.Position == playbackPosition && rfInspector.PreviewOptions.PreviewType == RfPreviewType.RfOnly)
            {
                heldRfFileSpectrum = null;
                lastRfFftRequest = 0;
            }
            else ResetRfMonitor();
#if REALTIME_RF
            if (request?.Ddd is not null || file?.SupportsVideo == true || file?.SupportsHifi == true)
            {
                void SelectDecoder(bool preservePreview)
                {
                    rfLocks = null;
                    var type = rfInspector.PreviewOptions.PreviewType;
                    timer.Interval = DesiredTimerInterval();
                    presented = 0;
                    bool keepVideoFrame = preservePreview && type.HasPicture() && previewBitmap is not null;
                    if (!keepVideoFrame)
                    {
                        rfGuide = null;
                        DiscardRfInspection();
                        ResetPreview(null);
                        ClearRfVideoScopes();
                    }
                    else
                    {
                        rfInspectionRenderVersion++;
                        heldPair = null;
                        heldDecoder = null;
                        lastField = Environment.TickCount64;
                    }
                    if (RfHasAudio || rfAudio is not null)
                        ConfigureRfAudioMeter(newSession: true);
                    if (activeAudioMonitor is { } current) current.Enabled = false;
                    activeAudioMonitor = null;
                    var old = Interlocked.Exchange(ref decoder, null);
                    if (old is not null)
                        retiring = retiring.IsCompletedSuccessfully ? old.StopAsync() : Task.WhenAll(retiring, old.StopAsync());
                    if (type == RfPreviewType.RfOnly) return;
                    var bar = rfInspector.PreviewOptions;
                    var options = RfDecoderOptions.Create(type, file?.Rate ?? request!.HardwareRate,
                        bar.PalPreview, bar.RestoreCvbs, bar.BetaProfileIndex, bar.LdAudioIndex) with
                    {
                        DecodeThreads = bar.Threads,
                        LaserDiscAc3PresentationDelay = TimeSpan.FromMilliseconds(bar.Ac3DelayMs)
                    };
                    if (!RealtimePreviewCapabilities.IsSupported(options))
                    {
                        if (keepVideoFrame)
                        {
                            rfGuide = null;
                            ResetPreview(null);
                            ClearRfVideoScopes();
                        }
                        SetStatus("PreviewFailed", () => $"{options.SourceFormat} / {options.Standard} / {options.InputSampleRateHz} Hz", InfoBarSeverity.Warning);
                        return;
                    }
                    if (options.AudioTrack != PreviewAudioTrack.None)
                        activeAudioMonitor = new LocalAudioMonitor(options.AudioTrack is PreviewAudioTrack.LaserDiscDigitalPcm or PreviewAudioTrack.LaserDiscDts ? 44100u : 48000u) { Enabled = rfFileSound, Volume = audioMonitorVolume };
                    Volatile.Write(ref decoder, new RfPreviewDecoder(options, rfAudio, rfInspector.PreviewOptions.AudioTrackLabel, activeAudioMonitor));
                    decoderError = null;
                }
                selectDecoder = SelectDecoder;
                onDecoderChanged = () =>
                {
                    // Defer decoder teardown/creation to the next UI turn so ComboBox popups close without stalling.
                    int version = ++decoderSwitchVersion;
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                    {
                        if (version != decoderSwitchVersion || stop.IsCancellationRequested || closing)
                            return;
                        SelectDecoder(preservePreview: true);
                    });
                };
                SelectDecoder(preservePreview: false);
                rfInspector.PreviewOptions.DecoderChanged += onDecoderChanged;
                offer = (bytes, size, first) => Volatile.Read(ref decoder)?.Offer(bytes, size, first);
            }
#endif
            rfInspector.SetRecording(true);
            RenderSourceRackList();
            UpdateControls();
            UpdateRfFrameClock();
            timer.Start();
            if (file is null)
                await rfSession.ReadReceiverAsync(vga, ReportRfMeasurement, stop, offer);
            else
            {
                RfFile.Text = file.Path;
                var ffmpeg = file.ContainerRate == 0 ? null : QcReports.FindTools().FfmpegPath;
                while (!stop.IsCancellationRequested)
                {
                    using var segment = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    playbackSegment = segment;
                    bool seeking = activeSeek != seekVersion;
                    activeSeek = seekVersion;
                    long start = playbackPosition;
                    var progress = new RfFilePlaybackSegment(start, file.Rate,
                        rfInspector.PreviewOptions.PreviewType == RfPreviewType.RfOnly ? pausedRfSegment : null);
                    pausedRfSegment = null;
                    try
                    {
                        if (seeking)
                        {
                            ClearRfMeasurements();
#if REALTIME_RF
                            selectDecoder?.Invoke(true);
#endif
                        }
                        var finalSpectrum = await Task.Run(() =>
                        {
                            void Report(RfMeasurement measurement)
                            {
                                var reading = progress.Report(measurement);
                                Volatile.Write(ref latestRfFileSpectrumWindow, progress.SpectrumWindow);
                                ReportRfMeasurement(reading);
                            }
                            try { file.Play(start, ffmpeg, Report, offer, segment.Token); }
                            catch (OperationCanceledException) when (segment.IsCancellationRequested) { }
                            if (segment.IsCancellationRequested && !stop.IsCancellationRequested) return null;
#if REALTIME_RF
                            if (Volatile.Read(ref decoder) is not null) return null;
#endif
                            // The composition clock stops at pause/EOF. Finish the last usable FFT on the reader thread.
                            return progress.ComputeFinalSpectrum();
                        });
                        if (activeSeek != seekVersion) continue;
                        bool pureRf = rfInspector.PreviewOptions.PreviewType == RfPreviewType.RfOnly;
                        if (pureRf && rfSeekDebounce.IsRunning && !stop.IsCancellationRequested)
                        {
                            rfSeekDebounce.Stop();
                            CommitDebouncedRfSeek();
                            continue;
                        }
                        if (pureRf && !closing && !rfSeekDebounce.IsRunning)
                        {
                            // playbackPosition is throttled while rendering. Resume at the reader's last report.
                            pausedRfSegment = progress;
                            playbackPosition = progress.Position;
                            if (progress.LastReport is { } last)
                            {
                                Volatile.Write(ref latestRfMeasurement, last);
                                RenderRfMeasurement(final: true);
                                rfFftAnalyzer.Reset();
                                heldRfFileSpectrum = finalSpectrum;
                                PaintRfInstruments(last, paused: true, pausedSpectrum: finalSpectrum);
                            }
                            else if (seeking && stop.IsCancellationRequested)
                                inspectSeek = true;
                            UpdateRfPlaybackPosition(file, force: true);
                        }
                        if (stop.IsCancellationRequested) break;
#if REALTIME_RF
                        reachedEnd = true;
#endif
                        if (!pureRf)
                        {
                            playbackPosition = file.Samples;
                            RenderRfMeasurement(final: true);
                            UpdateRfPlaybackPosition(file, force: true);
                        }
                        break;
                    }
                    finally { playbackSegment = null; }
                }
            }
            SetStatus("PreviewStopped", "RfReadyHint");
        }
        catch (Exception ex) { SetStatus("PreviewFailed", () => RfErrorMessage(ex), InfoBarSeverity.Error); }
        finally
        {
            timer.Stop();
            var pendingSeek = rfSeekDebounce.IsRunning;
            rfSeekDebounce.Stop();
#if REALTIME_RF
            decoderSwitchVersion++;
            rfLocks = null;
            rfInspector.PreviewOptions.DecoderChanged -= onDecoderChanged;
            activeAudioMonitor = null;
            await Task.WhenAll(retiring, decoder?.StopAsync(drain: reachedEnd) ?? Task.CompletedTask);
            if (reachedEnd && decoder is not null)
            {
                PresentPreview(decoder.ScopeFeed);
                if (previewFrame?.SourceTag is RfPreviewDecoder.FieldPair finalPair)
                {
                    heldPair = finalPair;
                    if (decoder.ScopeFeed.RenderScopes) decoder.ScopeFeed.VisitScopes(PaintVideoScopes);
                    PaintSignalScope(finalPair, force: true);
                }
                if (decoder.Error is { } error) SetStatus("PreviewFailed", () => error, InfoBarSeverity.Error);
            }
            bool hold = file is not null && heldPair is not null && previewBitmap is not null && decoder is not null;
            heldDecoder = hold ? decoder : null;
            if (hold && stop.IsCancellationRequested && activeSeek == seekVersion && !pendingSeek)
            {
                var selected = rfInspector.PreviewOptions.FieldMode switch { 2 => heldPair!.Top, 3 => heldPair!.Bottom, _ => heldPair!.First };
                playbackPosition = Math.Clamp((long)Math.Round(selected.Timestamp.TotalSeconds * file!.Rate), 0, file.Samples);
            }
            if (!hold) { heldPair = null; ClearRfVideoScopes(); }
#else
            bool hold = false;
#endif
            if (!hold) { ResetPreview(null); rfGuide = null; }
            if (!hold) ConfigureRfAudioMeter(newSession: true);
            inspectSeek |= pendingSeek || activeSeek != seekVersion;
        }
        return inspectSeek && rfInspector.PreviewOptions.PreviewType == RfPreviewType.RfOnly;
    }

    private TelemetryMetric[] RfTelemetry()
    {
        var selection = rfInspector.Selection;
        if (measuredSource is { } source && (source.Ddd != selection?.Ddd || source.Rtl != selection?.Rtl ||
            source.HardwareRate != selection?.HardwareRate || source.Rtl is not null && source.Frequency != selection?.Frequency))
        {
            measuredSource = null;
            ResetRfMonitor();
        }
        var m = displayedRfMeasurement;
        RfMeasureLabel.Text = L("RfPeakSpan");
        RfPeakSpan.Text = m is null ? "—" : m.B is null ? $"{m.A.Max - m.A.Min}" : $"{m.A.Max - m.A.Min} / {m.B.Max - m.B.Min}";
        if (RfMeasureFlyout.IsOpen) RenderRfDetails();
        long clips = (m?.A.Clips ?? 0) + (m?.B?.Clips ?? 0);
        List<TelemetryMetric> metrics = [
            new("rf-rate", L("RfMetricSampleRate"), (rfInspector.IsPlayback ? rfInspector.PlaybackFile?.Rate : selection?.Rate) is int rate ? $"{rate / 1e6:G} MSPS" : "—"),
            new("rf-clips", L("RfMetricAdcClips"), m is null ? "—" : clips.ToString("N0"),
                recentRfClip ? TelemetrySeverity.Caution : TelemetrySeverity.Normal)
        ];
        if (selection?.Ddd is { VendorId: 0x1209, ProductId: 0x2347 } && !rfInspector.IsPlayback)
            metrics.Add(RfFifoMetrics.DroppedSamples(m?.Fifo?.ObservedDroppedSamples,
                m?.FifoDisabled == true || m?.Fifo?.CoverageLimited == true, L("RfFifoLost"), settingsCulture));
#if REALTIME_RF
        if (rfLocks is { } locks)
        {
            var values = new List<string>(4);
            void Add(string channel, bool? locked)
            {
                if (locked.HasValue) values.Add(channel + (locked.Value ? " ✓" : " ×"));
            }
            Add("H", locks.HorizontalLocked);
            Add("V", locks.VerticalLocked);
            Add("C", locks.ColorLocked);
            Add("A", locks.AudioLocked);
            var unlockedSync = locks.HorizontalLocked == false || locks.VerticalLocked == false;
            metrics.Add(new("rf-locks", L("RfDecoderLock"), string.Join("  ", values),
                unlockedSync ? TelemetrySeverity.Caution : TelemetrySeverity.Normal, L("RfDecoderLockTooltip")));
        }
#endif
        return metrics.ToArray();
    }

    private async Task RecordRfAsync(RfRecording request)
    {
        bool preview = rfSession.PreviewActive;
        string prefix = Path.Combine(OutputPath.Text.Trim(), RecordingFileNaming.BuildPrefix(GetRecordingLabel(), DateTime.Now));
        string path = prefix + request.Suffix;
        var vga = rfInspector.VgaReader();
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        bool received = false;
        void ReportWriter(RfMeasurement m)
        {
            if (!preview) ReportRfMeasurement(m);
            Volatile.Write(ref received, true);
        }
        timer.Tick += (_, _) =>
        {
            if (!rfWriterActive && Volatile.Read(ref received))
            {
                rfWriterActive = true;
                RenderSourceRackList();
            }
            if (!preview) RenderRfMeasurement();
            UpdateRecordingClock();
        };
        try
        {
            var ffmpeg = request.Flac ? QcReports.FindTools().FfmpegPath : null;
            var recording = rfSession.RecordAsync(rfInspector.IsPlayback, request, prefix, ffmpeg, vga, ReportWriter);
            rfInspector.SetRecording(true);
            RenderSourceRackList();
            if (!preview) ResetRfMonitor();
            RenderCounts(null);
            RfFile.Text = path;
            timer.Start();
            displayedRecordingSeconds = -1;
            recordingClock.Restart();
            UpdateRecordingClock();
            UpdateControls();
            UpdateRfFrameClock();
            UpdateRecordingIndicator(true);
            SetStatus("RecordingActive", () => path);
            await recording;
            if (request.TestRamp) SetStatus("RfQcQueued", () => path);
            else SetStatus("RecordingSaved", () => path, InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            RfFile.Text = RfErrorMessage(ex);
            SetStatus("RecordingFailed", () => RfErrorMessage(ex), InfoBarSeverity.Error);
        }
        finally
        {
            timer.Stop();
            RenderRfMeasurement(final: true);
            recordingClock.Reset();
            UpdateRecordingIndicator(false);
            rfWriterActive = false;
            UpdateRfFrameClock();
            rfInspector.SetRecording(rfSession.PreviewActive);
            RenderSourceRackList();
            UpdateControls();
        }
    }

    private Task rfQcTail = Task.CompletedTask;

    private async Task RunRfQcAsync(RfRampQc qc, Task previous, Task result)
    {
        rfQcPendingCount++;
        UpdateControls();
        var entry = new QcSessionHistoryEntry(Guid.NewGuid(), qc.FinalPath + ".partial", Path.GetFileName(qc.FinalPath),
            QcEntryKind.RfRamp, DateTimeOffset.Now, "RfQcQueued", "", TelemetrySeverity.Info, [], RfSampleCount: qc.FileSamples);
        void Show(string titleKey, TelemetrySeverity severity, string detail, string path)
        {
            entry = entry with { TitleKey = titleKey, Severity = severity, Summary = detail, FilePath = path };
            var selected = QcCenterPage.DisplayedEntry;
            qcHistory.Record(entry);
            latestQcEntry = entry;
            if (qcStop is null && (selected is null || selected.Id == entry.Id))
                QcCenterPage.RenderEntry(entry);
            QcCenterPage.RenderHistory(qcHistory.Entries, QcCenterPage.DisplayedEntry?.Id);
            RenderQcSummaryBadge();
            UpdateQcNavBadge();
        }

        string samples = LocalFormat("RfQcSamples", qc.FileSamples);
        try
        {
            Show("RfQcQueued", TelemetrySeverity.Info, samples, entry.FilePath);
            await previous;
            Show("RfVerifyRamp", TelemetrySeverity.Info, samples, entry.FilePath);
            await result;
            Show("QcPassed", TelemetrySeverity.Normal, samples, qc.FinalPath);
        }
        catch (Exception ex)
        {
            Show("QcFailed", TelemetrySeverity.Danger, ex.Message, entry.FilePath);
        }
        finally
        {
            rfQcPendingCount = Math.Max(0, rfQcPendingCount - 1);
            if (!closing)
                UpdateControls();
        }
    }

    private void RfMeasureFlyout_Opened(object sender, object args) => RenderRfDetails();

    private void RenderRfDetails()
    {
        var m = displayedRfMeasurement;
        bool iq = m is null ? (rfInspector.IsPlayback ? rfInspector.PlaybackFile?.IsIq == true : rfInspector.Selection?.Rtl is not null) : m.B is not null;
        RfMeasureHeading.Text = L("RfMeasureHeading");
        RfChannelA.Text = iq ? "I" : "ADC";
        RfChannelB.Text = iq ? "Q" : "";
        void Column(RfLevels? ch, TextBlock min, TextBlock max, TextBlock pp, TextBlock rms, TextBlock clips, string empty)
        {
            min.Text = ch?.Min.ToString(settingsCulture) ?? empty;
            max.Text = ch?.Max.ToString(settingsCulture) ?? empty;
            pp.Text = ch is null ? empty : (ch.Max - ch.Min).ToString(settingsCulture);
            rms.Text = ch?.Rms.ToString("F1", settingsCulture) ?? empty;
            clips.Text = ch?.Clips.ToString("N0", settingsCulture) ?? empty;
        }
        Column(m?.A, RfMinA, RfMaxA, RfPpA, RfRmsA, RfClipsA, "—");
        Column(m?.B, RfMinB, RfMaxB, RfPpB, RfRmsB, RfClipsB, iq ? "—" : "");
        RfReading.Text = LocalFormat("RfInputSamples", m?.Frames.ToString("N0", settingsCulture) ?? "—",
            ((rfInspector.IsPlayback ? rfInspector.PlaybackFile?.Rate : rfInspector.Selection?.HardwareRate) / 1e6)?.ToString("G", settingsCulture) ?? "—");
        RfFile.Visibility = string.IsNullOrEmpty(RfFile.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool ShowRfPcmSpectrum => rfAudio is not null && rfSpectrumPcm;

    private void UpdateRfSpectrumSource()
    {
        if (rfAudio is null) rfSpectrumPcm = false;
        RfSpectrumSwitcher.Visibility = IsRfActive && rfAudio is not null && SpectrumBody.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        ApplySegmentState(RfSpectrumRfBtn, !ShowRfPcmSpectrum);
        ApplySegmentState(RfSpectrumPcmBtn, ShowRfPcmSpectrum);
        InstrumentFft.Visibility = IsRfActive && !ShowRfPcmSpectrum ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RfSpectrumSource_Click(object sender, RoutedEventArgs args)
    {
        if (!settingsReady || !IsRfActive || sender is not Button { Tag: string tag }) return;
        var nextPcm = tag == "PCM";
        if (rfSpectrumPcm == nextPcm) return;
        rfSpectrumPcm = nextPcm;
        UpdateRfSpectrumSource();
        ResetRfSpectrum();
        if (!ShowRfPcmSpectrum && displayedRfMeasurement is { } reading) PaintRfSpectrum(reading, force: true);
    }

    private void ResetRfSpectrum(bool clearScope = false)
    {
        lastInstrumentFftSequence = -1;
        InstrumentFft.Clear();
        if (clearScope)
        {
            rfFftAnalyzer.Reset();
            lastRfFftRequest = 0;
            heldRfFileSpectrum = null;
            lastScopeFftSequence = -1;
            ScopeFft.Clear();
        }
        spectrumPeakHoldValues = null;
        lastPaintedSpectrum = null;
        SpectrumTrace.Points.Clear();
        SpectrumPeakHold.Points.Clear();
        SpectrumFill.Points.Clear();
        PaintSpectrumScale(null);
        SpectrumMinFrequency.Text = "0 Hz";
        SpectrumMidFrequency.Text = SpectrumMaxFrequency.Text = "—";
    }

    private void PaintRfSpectrum(RfMeasurement measurement, bool force = false)
    {
        bool wantScope = RfScopeSource.SelectedIndex == 5 && RfStage.Visibility == Visibility.Visible;
        bool wantInstrument = !ShowRfPcmSpectrum && SpectrumBody.Visibility == Visibility.Visible && InstrumentsHost.Visibility == Visibility.Visible;
        if (!wantScope && !wantInstrument) return;
        if (heldRfFileSpectrum is { } held)
        {
            ApplyRfSpectrumFrame(held, wantScope, wantInstrument);
            return;
        }

        if (rfInspector.IsPlayback && Volatile.Read(ref latestRfFileSpectrumWindow) is { } fileWindow)
            measurement = fileWindow;
        var rate = rfInspector.IsPlayback ? rfInspector.PlaybackFile?.Rate : rfInspector.Selection?.HardwareRate;
        if (rate is null or <= 0 || measurement.FullScale <= 0 || measurement.A.Trace.Length < 4) return;

        if (force)
        {
            var frame = RfFftAnalyzer.Compute(measurement.A.Trace, measurement.B?.Trace ?? [], measurement.FullScale, rate.Value);
            ApplyRfSpectrumFrame(frame, wantScope, wantInstrument);
            return;
        }

        long now = Environment.TickCount64;
        if (now - lastRfFftRequest >= 40)
        {
            lastRfFftRequest = now;
            rfFftAnalyzer.Request(measurement.A.Trace, measurement.B?.Trace, measurement.FullScale, rate.Value);
        }
    }

    private void PaintCompletedRfSpectrum()
    {
        bool wantScope = RfScopeSource.SelectedIndex == 5 && RfStage.Visibility == Visibility.Visible;
        bool wantInstrument = !ShowRfPcmSpectrum && SpectrumBody.Visibility == Visibility.Visible && InstrumentsHost.Visibility == Visibility.Visible;
        if (!wantScope && !wantInstrument) return;

        if (rfFftAnalyzer.PeekLatest() is not { } frame) return;
        bool paintScope = wantScope && frame.Sequence != lastScopeFftSequence;
        bool paintInstrument = wantInstrument && frame.Sequence != lastInstrumentFftSequence;
        if (!paintScope && !paintInstrument) return;

        if (paintScope) lastScopeFftSequence = frame.Sequence;
        if (paintInstrument) lastInstrumentFftSequence = frame.Sequence;
        ApplyRfSpectrumFrame(frame, paintScope, paintInstrument);
    }

    private void ApplyRfSpectrumFrame(RfFftFrame frame, bool paintScope, bool paintInstrument)
    {
        if (paintScope)
            ScopeFft.Show(frame.Levels, frame.StartHz, frame.EndHz);
        if (!paintInstrument) return;
        var subtitle = frame.IsIq ? "RF · I/Q" : "RF · ADC";
        if (SecondaryInstrumentSubtitle.Text != subtitle)
            SecondaryInstrumentSubtitle.Text = subtitle;
        InstrumentFft.Show(frame.Levels, frame.StartHz, frame.EndHz);
    }

    private long lastRfStatusPaint;
    private long lastRfStatusClips;
    private bool recentRfClip;

    private void RenderRfMeasurement(bool final = false)
    {
        var m = Interlocked.Exchange(ref latestRfMeasurement, null);
        if (final && !PauseMainWindowRendering) PaintPendingRfInstruments();
        m ??= final ? displayedRfMeasurement : null;
        if (m is null) return;
        displayedRfMeasurement = m;
        long now = Environment.TickCount64;
        if (!final && now - lastRfStatusPaint < 100) return;
        lastRfStatusPaint = now;
        long clips = m.A.Clips + (m.B?.Clips ?? 0);
        bool hasNewClips = clips > lastRfStatusClips;
        if (recentRfClip != hasNewClips)
        {
            recentRfClip = hasNewClips;
            QuickSourceDot.Fill = ThemeBrush(ResolveRfDotBrushKey());
        }
        lastRfStatusClips = clips;
        measuredSource = rfInspector.Selection;
        RenderCounts(null);
        var telemetry = new List<string>();
        double? fifoUsedPct = null;
        if (m.Fifo is { } f)
        {
            fifoUsedPct = f.DepthWords > 0 ? 100d * f.UsedWords / f.DepthWords : null;
            string limit = f.CoverageLimited || m.FifoDisabled ? "≥" : "";
            telemetry.Add(LocalFormat("RfFifoLevels", f.UsedWords, f.DepthWords, f.RunPeakWords,
                100d * f.RunPeakWords / f.DepthWords, limit, f.NearFullSamples));
        }
        if (m.LegacyMarkerState is { } state) telemetry.Add(L("RfMarker" + state));
        if (m.FifoDisabled) telemetry.Add(L("RfFifoStopped"));
        rfInspector.SetTelemetry(string.Join(Environment.NewLine, telemetry), fifoUsedPct);
    }

    private void PaintRfInstruments(RfMeasurement m, bool deferMeterPaint = false, bool paused = false, RfFftFrame? pausedSpectrum = null)
    {
        bool wantScope = RfScopeSource.SelectedIndex == 5 && RfStage.Visibility == Visibility.Visible;
        bool wantInstrument = !ShowRfPcmSpectrum && SpectrumBody.Visibility == Visibility.Visible && InstrumentsHost.Visibility == Visibility.Visible;
        if (pausedSpectrum is not null)
            ApplyRfSpectrumFrame(pausedSpectrum, wantScope, wantInstrument);
        else if (wantScope || wantInstrument)
            PaintRfSpectrum(m, force: paused);
        RfMeterA.Show(m.B is null ? "ADC" : "I", m.A, m.FullScale, applyTransforms: !deferMeterPaint);
        if (m.B is not null) RfMeterB.Show("Q", m.B, m.FullScale, applyTransforms: !deferMeterPaint);
        if (RfStage.Visibility == Visibility.Visible && RfScopeSource.SelectedIndex == 0)
        {
            long now = Environment.TickCount64;
            if (lastRfTracePaint == 0 || now - lastRfTracePaint >= 33)
            {
                lastRfTracePaint = now;
                RfTraceA.Points = RfAdcTrace(m.A, m.FullScale);
                if (m.B is not null) RfTraceB.Points = RfAdcTrace(m.B, m.FullScale);
            }
        }
    }

}
