using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using CaptureRack.Studio;
using Microsoft.UI.Xaml;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace
{
    private IStudioCameraInput? camera;
    private PreviewFeed? cameraFeed;
    private string? reportedCameraPath;
    internal event Action<string, global::CaptureRack.QualityControl.QcCaptureLog?>? CameraRecordingPublished;

    internal static bool CameraAvailable =>
#if WINDOWS_CAPTURE
        OperatingSystem.IsWindows();
#else
        false;
#endif

    internal bool CameraNeedsClose => cameraFeed != null || camera?.IsFinalizing == true || camera is DeckLinkMonitorInput { IsScanning: true };
    internal Task StopCameraForCloseAsync() => camera?.StopForCloseAsync() ?? Task.CompletedTask;

    internal void SelectCamera(bool selected, DeckLinkMonitorInput? deckLink = null, UIElement? inspectorView = null)
    {
        if (selected == (camera != null) && ReferenceEquals(camera as DeckLinkMonitorInput, deckLink)) return;
        if (camera != null) camera.StateChanged -= CameraChanged;
        (camera as IDisposable)?.Dispose();
        CameraInspector.Content = null;
        camera = deckLink;
        reportedCameraPath = null;
#if WINDOWS_CAPTURE
        if (selected && deckLink == null && OperatingSystem.IsWindows())
        {
            var view = new global::CaptureRack.App.Views.DirectShowCapabilitiesView();
            view.RestoreSettings(SpeakerPreferences.Camera ?? new());
            view.SettingsPersistenceRequested += (_, _) =>
            {
                if (!OperatingSystem.IsWindows() || !ReferenceEquals(camera, view)) return;
                SpeakerPreferences = SpeakerPreferences with { Camera = view.ExportSettings() };
                SaveSpeakerPreferences();
            };
            camera = view;
            PlaybackDevices.SelectedId = SpeakerPreferences.DeviceId;
        }
#endif
        if (selected && deckLink == null && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())) camera = new DesktopCameraInspector(SpeakerBackend, () => SpeakerPreferences.DeviceId);
        if (camera != null)
        {
            camera.SetRecordingTarget(() => OutputDirectory.Text.Trim(), () => OutputCard.RecordingLabelBox.Text,
                () => SelectedEncoding().Encoding, () => SelectedEncoding().Encoding);
            camera.Bind(StudioLabels.Get);
            camera.StateChanged += CameraChanged;
        }
        CameraInspector.Content = inspectorView ?? (camera is DesktopCameraInspector desktop ? desktop.Card : camera as UIElement);
        CameraInspector.Visibility = camera is null ? Visibility.Collapsed : Visibility.Visible;
        TestInspector.Visibility = camera is null ? Visibility.Visible : Visibility.Collapsed;
        if (camera is DesktopCameraInspector inspector) inspector.Refresh();
        ClearPreview();
        SetCameraControls();
        UpdateSpeakerRoutes();
        RefreshLayout();
        UpdateCommands();
    }

    private bool ShowNtscGuide => camera is null || camera is DeckLinkMonitorInput { HasNtscGuide: true };

    internal void RefreshDeckLinkSelection()
    {
        if (camera is not DeckLinkMonitorInput input) return;
        CameraChanged(input, EventArgs.Empty);
        if (frame == null) FitPicture();
    }

    private void SetCameraControls()
    {
        var caps = CurrentCapabilities;
        MonitorOptions.ApplyCapabilities(caps, camera?.HasDeinterlace ?? true, ShowNtscGuide, false);
        MonitorOptions.SetNtscGuideAvailable(ShowNtscGuide);
        MonitorOptions.SetCropLines(ShowNtscGuide ? PreviewRaster.Ntsc486Reference.Crop : null);
        LayoutStrip.ShowAvailable(Presentation);
        SplitRightSwitcher.SplitSpectrumBtn.Visibility = Presentation.OffersSplitSpectrum ? Visibility.Visible : Visibility.Collapsed;
        SplitRightSwitcher.SplitEventsBtn.Visibility = caps.SupportsEvents ? Visibility.Visible : Visibility.Collapsed;
        Metrics.Show(camera?.BuildLiveTelemetry(cameraFeed?.SkippedFrames ?? 0, StudioLabels.Get, StudioLabels.Culture)
            ?? VideoTelemetry.IdleMetrics(StudioLabels.Get));
    }

    internal void ApplyCameraLanguage() => camera?.Bind(StudioLabels.Get);

    private void CameraChanged(object? sender, EventArgs args)
    {
        if (camera is not { } input || !ReferenceEquals(sender, input) || closed) return;
        SetCameraControls();
        UpdateCommands();
        RefreshLayout();
        UpdateSpeakerRoutes();
        UpdateClock();
        if (input.SavedPath is { } saved && saved != reportedCameraPath)
        {
            reportedCameraPath = saved;
            CameraRecordingPublished?.Invoke(saved, (input as DeckLinkMonitorInput)?.CaptureLog);
        }
        if (input.RecordingDetail is { } detail) ShowClipStatus(detail, path: input.SavedPath);
        if (input.PreviewFailure is { } error) ShowClipStatus(StudioLabels.Get("PreviewFailed"), error);
    }

    private async Task StartCameraPreviewAsync(IStudioCameraInput input)
    {
        if (cameraFeed != null || !input.CanStart) return;
        do
        {
            await RunCameraPreviewAsync(input);
        }
        while (input is DeckLinkMonitorInput deckLink && deckLink.TakePreviewRestart() &&
            !closed && ReferenceEquals(camera, input) && cameraFeed == null && input.CanStart);
    }

    private async Task RunCameraPreviewAsync(IStudioCameraInput input)
    {
        using var feed = new PreviewFeed();
        cameraFeed = feed;
        try
        {
            ApplyDisplay();
            RefreshLayout();
            var running = input.StartAsync(feed);
            input.SetAudioMonitorRoute(SpeakerPreferences.Route);
            input.SetAudioMonitor(SpeakerPreferences.AudioMonitorEnabled, SpeakerPreferences.AudioMonitorVolume);
            UpdateCommands();
            UpdateClock();
            await running;
        }
        catch (Exception ex)
        {
            ShowClipStatus(StudioLabels.Get("PreviewFailed"), ex.Message);
        }
        finally
        {
            cameraFeed = null;
            if (ReferenceEquals(camera, input) && !closed)
            {
                ClearPreview();
                CameraChanged(input, EventArgs.Empty);
            }
        }
    }

    private void PaintCamera(IStudioCameraInput input, PreviewFeed feed)
    {
        var now = Environment.TickCount64;
        if (now >= nextMetricsUpdate)
        {
            var elapsed = ClipClock.Update(input.IsRecording);
            if (fullscreen && input.IsRecording) FullCommands.UpdateClockText(elapsed);
            if (displayedAudio != input.AudioInfo)
            {
                displayedAudio = input.AudioInfo;
                PictureHud.ShowAudio(displayedAudio, StudioLabels.Get, StudioLabels.Culture);
            }
            Metrics.Show(input.BuildLiveTelemetry(feed.SkippedFrames, StudioLabels.Get, StudioLabels.Culture));
            if (input is DeckLinkMonitorInput deckLink && EventRows.Visibility == Visibility.Visible &&
                deckLink.ReadEvents(feed.SkippedFrames) is { } events)
                PaintEvents(events);
            UpdateSpeakerStatus();
            nextMetricsUpdate = now + 250;
        }
        if (canRecord != input.CanRecord) UpdateCommands();
        var previousNoInput = frame?.NoInput;
        if (feed.TryTakeLatest(ref frame) && frame != null) PaintFrame(frame, previousNoInput);
        if (feed.RenderScopes) feed.VisitScopes(PaintScope);
        var levels = input.ReadAudioLevels();
        if (InstrumentDeck.SpectrumBody.Visibility == Visibility.Visible) PaintSpectrum(levels);
        if (AudioPanel.Visibility == Visibility.Visible && levels != null)
        {
            AudioPanel.UpdateLevels(levels, StudioLabels.Culture);
            AudioPanel.StepBallistics();
        }
    }
}
