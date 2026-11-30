using CaptureRack.Audio;
using CaptureRack.App.Controls;
using CaptureRack.App.Views;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private bool previewFullscreen;
    private bool fullscreenCoversMainDisplay;
    private bool enteringFullscreen;
    private FullscreenPreviewWindow? fullscreenWindow;
    private readonly DispatcherQueueTimer previewHoverTimer;
    private readonly ScalarTransition previewFullscreenFade = new() { Duration = TimeSpan.FromMilliseconds(60) };
    private bool previewHoverReady;
    private bool previewTouchControlsVisible;

    private bool PauseMainWindowRendering =>
        FullscreenRenderPolicy.ShouldPauseMainWindowRendering(previewFullscreen, fullscreenCoversMainDisplay);

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated &&
            !enteringFullscreen && previewFullscreen && fullscreenCoversMainDisplay)
            SetPreviewFullscreen(false);
    }

    private void PreviewSurface_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
            return;

        previewHoverReady |= previewTouchControlsVisible;
        previewTouchControlsVisible = false;
        if (!previewHoverReady && !previewHoverTimer.IsRunning)
            previewHoverTimer.Start();
        UpdatePreviewFullscreenButton();
    }

    private void PreviewSurface_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
            return;

        previewHoverTimer.Stop();
        previewHoverReady = false;
        UpdatePreviewFullscreenButton();
    }

    private void PreviewSurface_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.PointerDeviceType == PointerDeviceType.Mouse)
            return;

        previewTouchControlsVisible = !previewTouchControlsVisible;
        UpdatePreviewFullscreenButton();
    }

    private void PreviewSurface_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        PreviewFullscreenGesture.Complete(PreviewMonitorHousing, e, () => SetPreviewFullscreen(true));
    }

    private void PreviewFullscreen_Click(object sender, RoutedEventArgs e) =>
        SetPreviewFullscreen(!previewFullscreen);

    private void PreviewFullscreen_FocusChanged(object sender, RoutedEventArgs e) =>
        UpdatePreviewFullscreenButton();

    private void PreviewFullscreen_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (previewFullscreen)
        {
            SetPreviewFullscreen(false);
            args.Handled = true;
            return;
        }

        if (activePage != ActiveAppPage.Capture || !ActiveWorkspaceCapabilities.SupportsVideoPreview ||
            EffectiveWorkspaceLayout is not (WorkspaceLayoutMode.Focus or WorkspaceLayoutMode.Split))
            return;

        SetPreviewFullscreen(true);
        args.Handled = true;
    }

    private void ExitPreviewFullscreen_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (previewFullscreen)
        {
            SetPreviewFullscreen(false);
            args.Handled = true;
            return;
        }

        if (AnyDropdownOpen() || (RootShell.XamlRoot is { } root &&
            Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is not Microsoft.UI.Xaml.Controls.ToolTip)))
            return;

        if (activePage == ActiveAppPage.Capture && inspectorOverlayOpen)
        {
            inspectorOverlayOpen = false;
            UpdateInspectorLayout();
            args.Handled = true;
            return;
        }

        if (activePage == ActiveAppPage.Settings && TryBackFromSettings())
            args.Handled = true;
    }

    private void UpdatePreviewFullscreenButton()
    {
        var visible = !previewFullscreen && (previewHoverReady || previewTouchControlsVisible ||
            PreviewFullscreenButton.FocusState == FocusState.Keyboard);
        var opacity = visible ? 1 : 0;
        if (PreviewFullscreenButton.Opacity != opacity)
        {
            PreviewFullscreenButton.OpacityTransition = StudioFeedback.AnimationsEnabled
                ? previewFullscreenFade : null;
            PreviewFullscreenButton.Opacity = opacity;
        }
        PreviewFullscreenButton.IsHitTestVisible = visible;
    }

    private void UpdatePreviewFullscreenIcon()
    {
        PreviewFullscreenIcon.Glyph = previewFullscreen ? "\uE73F" : "\uE740";
        AutomationProperties.SetName(PreviewFullscreenButton,
            L(previewFullscreen ? "ExitPreviewFullScreen" : "PreviewFullScreen"));
    }

    private void CloseFullscreenPreviewWindow(bool suppressRestore) =>
        SetPreviewFullscreen(false, suppressRestore);

    private void SetPreviewFullscreen(bool fullscreen, bool suppressRestore = false)
    {
        if (previewFullscreen == fullscreen)
            return;

        if (fullscreen)
        {
            if (closing || closeAfterQc || finishingMediaForClose ||
                (!HasLiveCapture && !IsRfActive) || !ActiveWorkspaceCapabilities.SupportsVideoPreview)
                return;

            enteringFullscreen = true;
            try
            {
                var mainDisplay = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
                var window = new FullscreenPreviewWindow(mainDisplay);
                window.ExitRequested += FullscreenWindow_ExitRequested;
                window.TogglePreviewRequested += FullscreenWindow_TogglePreviewRequested;
                window.ToggleRecordRequested += FullscreenWindow_ToggleRecordRequested;
                window.ToggleAudioMonitorRequested += FullscreenWindow_ToggleAudioMonitorRequested;
                window.SwitchDisplayRequested += FullscreenWindow_SwitchDisplayRequested;
                window.StepFieldRequested += FullscreenWindow_StepFieldRequested;

                fullscreenWindow = window;
                previewFullscreen = true;
                fullscreenCoversMainDisplay = window.TargetDisplayId == mainDisplay.DisplayId;

                // Pause redundant main-window preview, scope, and recording-indicator animations when covered on the same display.
                if (PauseMainWindowRendering)
                {
                    PreviewImage.Source = null;
                    if (preview is { } feed)
                        feed.RenderScopes = false;
                    UpdateRecordingIndicator(recordingClock.IsRunning);
                }
                UpdateRfFrameClock();

                SyncFullscreenPreviewWindow();
                previewTouchControlsVisible = false;
                UpdatePreviewFullscreenIcon();
                UpdatePreviewFullscreenButton();
                window.ShowWithFade();
            }
            finally
            {
                enteringFullscreen = false;
            }
        }
        else
        {
            previewFullscreen = false;
            fullscreenCoversMainDisplay = false;
            var window = fullscreenWindow;
            fullscreenWindow = null;

            if (window is not null)
            {
                window.ExitRequested -= FullscreenWindow_ExitRequested;
                window.TogglePreviewRequested -= FullscreenWindow_TogglePreviewRequested;
                window.ToggleRecordRequested -= FullscreenWindow_ToggleRecordRequested;
                window.ToggleAudioMonitorRequested -= FullscreenWindow_ToggleAudioMonitorRequested;
                window.SwitchDisplayRequested -= FullscreenWindow_SwitchDisplayRequested;
                window.StepFieldRequested -= FullscreenWindow_StepFieldRequested;
            }

            // Re-attach the live preview bitmap and resume scopes BEFORE closing the overlay window
            // so the untouched main window underneath appears immediately with zero black flash.
            var restoreMainWindow = !suppressRestore && !closing;
            if (restoreMainWindow)
            {
                PreviewImage.Source = previewBitmap;
                if (preview is { } feed)
                {
                    feed.RenderScopes = FullscreenRenderPolicy.ShouldRenderVideoScopes(
                        pauseMainWindowRendering: false,
                        EffectiveWorkspaceLayout is WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Scopes);
                }
                nextMonitorFrame = 0;
                RenderPreviewCaption();
                UpdateRecordingIndicator(recordingClock.IsRunning);
                UpdateRfFrameClock();
                ApplySafeAreaOverlay();
                UpdateMonitorLayout();
            }

            window?.CloseCleanly();

            previewTouchControlsVisible = false;
            if (restoreMainWindow)
            {
                UpdatePreviewFullscreenIcon();
                UpdatePreviewFullscreenButton();
                Activate();
            }
        }
    }

    private void SyncFullscreenPreviewWindow()
    {
        if (fullscreenWindow is not { } window)
            return;

        var hasFrame = previewCaption is not null && previewBitmap is not null;
        window.SetPreviewImage(previewBitmap, hasFrame);
        window.UpdatePlaceholder(
            PreviewPlaceholderText.Text,
            IsCaptureInputActive && !hasFrame && (LiveMediaSource?.HasPreview ?? true));
        window.UpdateGeometry(
            previewAspectRatio,
            showSafeArea,
            NtscGuideEnabled, CurrentGuideRaster);

        var recordingActive = IsCaptureRecording && qcStop is null;
        var finalizing = (recordingTransition && qcStop is null) || LiveMediaSource?.IsFinalizing == true;
        var isRfPlayback = IsRfActive && rfInspector.IsPlayback;
        var showAudio = ActiveWorkspaceCapabilities.SupportsLocalAudioMonitor;
        var audioOn = (RfHasAudio ? rfFileSound : audioMonitorEnabled) && audioMonitorVolume > 0.005;
        string? routeTag = null;
        if (visibleAudio is { ChannelCount: > 2 } audio && audioMonitorRoute != AudioMonitorRoute.Default)
        {
            routeTag = audioMonitorRoute.Mode == AudioMonitorMode.Downmix
                ? L("AudioMonitorDownmixShort")
                : AudioChannelLayoutHelper.PairCompactLabel(audioMonitorRoute.PairIndex, audio.ChannelCount);
        }
        var clockText = isRfPlayback && !recordingClock.IsRunning
            ? RfPlaybackTime.Text
            : RecordingElapsed.Text;
        var showClock = recordingClock.IsRunning || (isRfPlayback && rfInspector.PlaybackFile is not null);
        var displayCount = DisplayArea.FindAll().Count;

        var showFieldStep = isRfPlayback && RfHasVideoOutput && rfInspector.PlaybackFile is not null;
        var canStepField = CanStepRfField || CanPauseAndStepRfField;
        window.UpdateChrome(
            L("PreviewImage"),
            StageSignalText.Text,
            signalDotBrushKey,
            recordingActive,
            finalizing,
            clockText,
            showClock,
            workspaceCommands.ShowRecording,
            workspaceCommands.Recording.Enabled,
            RecordActionLabel.Text,
            RecordButton.Style,
            L("ExitPreviewFullScreen"),
            showAudioMute: showAudio,
            audioMonitorActive: audioOn,
            audioMuteTooltip: L(audioOn ? "AudioMonitorOnTooltip" : "AudioMonitorOffTooltip"),
            audioRouteBadge: routeTag,
            showPlaybackButton: isRfPlayback,
            playbackPlaying: rfSession.PreviewActive,
            playbackEnabled: workspaceCommands.PreviewOrPlayback.Enabled,
            playbackLabel: L(rfSession.PreviewActive ? "RfPause" : "RfPlay"),
            showFieldStep: showFieldStep,
            fieldStepEnabled: canStepField,
            stepBackTooltip: L("RfStepPrevTooltip"),
            stepForwardTooltip: L("RfStepNextTooltip"),
            showSwitchDisplay: displayCount > 1,
            switchDisplayTooltip: L("FullscreenDisplayTooltip"));
        window.UpdateTransportTooltips(LocalizedReason(workspaceCommands.PreviewOrPlayback), LocalizedReason(workspaceCommands.Recording));
    }

    private void FullscreenWindow_SwitchDisplayRequested(object? sender, EventArgs e)
    {
        if (fullscreenWindow is not { } window)
            return;

        var displays = DisplayArea.FindAll();
        if (displays.Count <= 1)
            return;

        var currentIdx = -1;
        for (var i = 0; i < displays.Count; i++)
        {
            if (displays[i].DisplayId == window.TargetDisplayId)
            {
                currentIdx = i;
                break;
            }
        }
        var next = displays[(currentIdx + 1) % displays.Count];
        var mainDisplay = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        fullscreenCoversMainDisplay = next.DisplayId == mainDisplay.DisplayId;
        enteringFullscreen = true;
        try
        {
            window.MoveToDisplay(next);
        }
        finally
        {
            enteringFullscreen = false;
        }
        if (!PauseMainWindowRendering)
        {
            PreviewImage.Source = previewBitmap;
            if (preview is { } feed)
            {
                feed.RenderScopes = FullscreenRenderPolicy.ShouldRenderVideoScopes(
                    pauseMainWindowRendering: false,
                    EffectiveWorkspaceLayout is WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Scopes);
            }
            nextMonitorFrame = 0;
        }
        else
        {
            PreviewImage.Source = null;
            if (preview is { } feed)
                feed.RenderScopes = false;
        }
        UpdateRecordingIndicator(recordingClock.IsRunning);
        UpdateRfFrameClock();
    }

    private void FullscreenWindow_ExitRequested(object? sender, EventArgs e) =>
        SetPreviewFullscreen(false);

    private void FullscreenWindow_TogglePreviewRequested(object? sender, EventArgs e)
    {
        if (activePage == ActiveAppPage.Capture && workspaceCommands.PreviewOrPlayback.Enabled)
            StartButton_Click(StartButton, new RoutedEventArgs());
    }

    private void FullscreenWindow_ToggleRecordRequested(object? sender, EventArgs e)
    {
        if (activePage == ActiveAppPage.Capture && workspaceCommands.Recording.Enabled)
            RecordButton_Click(RecordButton, new RoutedEventArgs());
    }

    private void FullscreenWindow_ToggleAudioMonitorRequested(object? sender, EventArgs e)
    {
        if (activePage == ActiveAppPage.Capture && (HasLiveCapture || RfHasAudio) && ActiveWorkspaceCapabilities.SupportsLocalAudioMonitor)
            ToggleAudioMonitor();
    }

    private void FullscreenWindow_StepFieldRequested(object? sender, bool forward)
    {
#if REALTIME_RF
        if (activePage == ActiveAppPage.Capture && IsRfActive && rfInspector.IsPlayback)
            TriggerRfFieldStep(forward);
#endif
    }
}
