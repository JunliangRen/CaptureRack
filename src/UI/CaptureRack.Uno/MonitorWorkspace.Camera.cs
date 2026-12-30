using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.Video;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Studio;
using Microsoft.UI.Xaml;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace
{
    private IStudioMediaInput? camera;
    private StudioSource? mediaSource;
    private bool FireWireSelected => mediaSource == StudioSourceCatalog.FireWire;
    private PreviewFeed? cameraFeed;
    internal event Action<string, QcCaptureLog?, string?>? CameraRecordingPublished;

    internal static bool CameraAvailable =>
#if WINDOWS_CAPTURE
        OperatingSystem.IsWindows();
#else
        false;
#endif

#if WINDOWS_CAPTURE
    [System.Runtime.Versioning.SupportedOSPlatformGuard("windows")]
    internal static bool FireWireAvailable => OperatingSystem.IsWindows() && global::CaptureRack.App.Views.FireWireCaptureView.IsSourceAvailable;
#else
    internal static bool FireWireAvailable => global::CaptureRack.App.Views.FireWireCaptureView.IsSourceAvailable;
#endif

    internal bool CameraNeedsClose => cameraFeed != null || camera?.IsFinalizing == true || camera is DeckLinkMonitorInput { IsScanning: true };
    internal Task StopCameraForCloseAsync() => camera?.StopForCloseAsync() ?? Task.CompletedTask;

    internal void SelectMediaInput(StudioSource? source, DeckLinkMonitorInput? deckLink = null, UIElement? inspectorView = null)
    {
        if (source == mediaSource && ReferenceEquals(camera as DeckLinkMonitorInput, deckLink)) return;
        if (camera != null)
        {
            camera.StateChanged -= CameraChanged;
            camera.RecordingPublished -= OnCameraRecordingPublished;
        }
        (camera as IDisposable)?.Dispose();
        CameraInspector.Content = null;
        camera = deckLink;
        mediaSource = source;
        if (FireWireSelected && FireWireAvailable)
        {
            var view = new global::CaptureRack.App.Views.FireWireCaptureView();
            view.RestoreSettings(SpeakerPreferences.FireWire ?? new());
            view.SettingsPersistenceRequested += (_, _) =>
            {
                if (!FireWireAvailable || !ReferenceEquals(camera, view)) return;
                SpeakerPreferences = SpeakerPreferences with { FireWire = view.ExportSettings() };
                SaveSpeakerPreferences();
            };
            view.Bind(StudioLabels.Get, () => OutputDirectory.Text.Trim(), () => OutputCard.RecordingLabelBox.Text);
            camera = view;
#if PORTABLE_FIREWIRE
            view.SetSpeakerDevice(SpeakerPreferences.DeviceId);
#else
            PlaybackDevices.SelectedId = SpeakerPreferences.DeviceId;
#endif
        }
#if WINDOWS_CAPTURE
        else if (source == StudioSourceCatalog.DirectShow && OperatingSystem.IsWindows())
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
        if (!FireWireSelected && source != null && deckLink == null && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
        {
            var view = new DesktopCameraInspector(SpeakerBackend, () => SpeakerPreferences.DeviceId, SpeakerPreferences.Camera ?? new());
            view.SettingsChanged += settings =>
            {
                if (!ReferenceEquals(camera, view)) return;
                SpeakerPreferences = SpeakerPreferences with { Camera = settings };
                SaveSpeakerPreferences();
            };
            camera = view;
        }
        if (camera != null)
        {
            if (camera is IStudioCameraInput configurable)
                configurable.SetRecordingTarget(() => OutputDirectory.Text.Trim(), () => OutputCard.RecordingLabelBox.Text,
                    () => SelectedEncoding().Encoding, () => SelectedEncoding().Encoding);
            if (!FireWireSelected) camera.Bind(StudioLabels.Get);
            camera.RecordingPublished += OnCameraRecordingPublished;
            camera.StateChanged += CameraChanged;
        }
        CameraInspector.Content = inspectorView ?? (camera is DesktopCameraInspector desktop ? desktop.Card : camera as UIElement);
        CameraInspector.Visibility = camera is null ? Visibility.Collapsed : Visibility.Visible;
        TestInspector.Visibility = camera is null ? Visibility.Visible : Visibility.Collapsed;
        if (camera is DesktopCameraInspector inspector) inspector.Refresh();
        ClearPreview();
        SetCameraControls();
        RefreshLayout();
        UpdateCommands();
    }

    private void RefreshInputFilename()
    {
        var label = OutputCard.RecordingLabelBox.Text;
        OutputCard.RecordingFilenamePreview.Text = sourceAvailable && camera == null
            ? DeckLinkClip.PreviewName(RecordingPaths.TestSignalLabel(label), CapturePixelFormat.V210,
                CaptureAudioFormat.Pcm16, (uint)SourceChannels, SelectedEncoding().Encoding)
            : camera?.BuildFilenamePreview(label) ?? RecordingPaths.DisplayPrefix(label);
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
        StageGrid.ShowAvailableLayouts(Presentation);
        Metrics.Show(camera?.BuildLiveTelemetry(cameraFeed?.SkippedFrames ?? 0, StudioLabels.Get, StudioLabels.Culture)
            ?? VideoTelemetry.IdleMetrics(StudioLabels.Get));
    }

    internal void ApplyCameraLanguage() => camera?.Bind(StudioLabels.Get);

    private void OnCameraRecordingPublished(string path, QcCaptureLog? log) =>
        CameraRecordingPublished?.Invoke(path, log, camera?.RecordingReportError);

    private void CameraChanged(object? sender, EventArgs args)
    {
        if (camera is not { } input || !ReferenceEquals(sender, input) || closed) return;
        if (frame == null) MonitorOptions.Scan.Observe((input as DeckLinkMonitorInput)?.Mode?.IsInterlaced);
        SetCameraControls();
        UpdateCommands();
        RefreshLayout();
        UpdateSpeakerRoutes();
        UpdateClock();
        if (input.RecordingDetail is { } detail)
        {
            if (input.RecordingReportError != null && input.SavedPath != null)
                ShowClipStatus(StudioLabels.Get("RecordingSaved"), detail, input.SavedPath, InfoBarSeverity.Warning);
            else
                ShowClipStatus(detail, path: input.SavedPath);
        }
        if (input.PreviewFailure is { } error) ShowClipStatus(StudioLabels.Get("PreviewFailed"), error, severity: InfoBarSeverity.Error);
    }

    private async Task StartCameraPreviewAsync(IStudioMediaInput input)
    {
        if (cameraFeed != null || !input.CanStart) return;
        do
        {
            await RunCameraPreviewAsync(input);
        }
        while (input is DeckLinkMonitorInput deckLink && deckLink.TakePreviewRestart() &&
            !closed && ReferenceEquals(camera, input) && cameraFeed == null && input.CanStart);
    }

    private async Task RunCameraPreviewAsync(IStudioMediaInput input)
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
            ShowClipStatus(StudioLabels.Get("PreviewFailed"), ex.Message, severity: InfoBarSeverity.Error);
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

    private void PaintCamera(IStudioMediaInput input, PreviewFeed feed)
    {
        if (FireWireAvailable && input is global::CaptureRack.App.Views.FireWireCaptureView tape) tape.RefreshPreviewHud(PictureHud);
        var now = Environment.TickCount64;
        if (now >= nextMetricsUpdate)
        {
            var elapsed = ClipClock.Update(input.IsRecording);
            if ((fullscreen || externalPreview != null) && input.IsRecording) FullCommands.UpdateClockText(elapsed);
            var audioInfo = input.AudioInfo;
            if (displayedAudio != audioInfo)
            {
                if (audioInfo == null) ResetMonitorAudio();
                displayedAudio = audioInfo;
                PictureHud.ShowAudio(displayedAudio, StudioLabels.Get, StudioLabels.Culture);
            }
            Metrics.Show(input.BuildLiveTelemetry(feed.SkippedFrames, StudioLabels.Get, StudioLabels.Culture));
            if (input is DeckLinkMonitorInput deckLink && EventRows.Visibility == Visibility.Visible &&
                deckLink.ReadEvents(feed.SkippedFrames) is { } events)
                PaintEvents(events);
            UpdateSpeakerStatus();
            if (frame == null) UpdatePreviewPlaceholder();
            nextMetricsUpdate = now + 250;
        }
        if (canRecord != input.CanRecord) UpdateCommands();
        if (!PictureVisible) return;
        var previousNoInput = frame?.NoInput;
        if (feed.TryTakeLatest(ref frame) && frame != null) PaintFrame(frame, previousNoInput);
        if (feed.RenderScopes) feed.VisitScopes(PaintScope);
        var levels = input.ReadAudioLevels();
        if (InstrumentDeck.SpectrumBody.Visibility == Visibility.Visible) PaintSpectrum(levels);
        ShowMonitorLevels(levels);
    }
}
