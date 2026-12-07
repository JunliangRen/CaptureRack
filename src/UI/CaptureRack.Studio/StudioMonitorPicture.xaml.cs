using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioMonitorPicture : Grid
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer previewHoverTimer;
    partial void ApplyFullscreenButtonTransition();
    private bool previewHoverReady;
    private bool previewTouchControlsVisible;

    private bool previewFullscreen;
    internal event Action? FullscreenRequested;
    internal Action<UIElement, DoubleTappedRoutedEventArgs, Action>? CompleteDoubleTap { get; set; }

    public StudioMonitorPicture()
    {
        InitializeComponent();
        previewHoverTimer = DispatcherQueue.CreateTimer();
        previewHoverTimer.Interval = TimeSpan.FromMilliseconds(200);
        previewHoverTimer.IsRepeating = false;
        previewHoverTimer.Tick += (_, _) =>
        {
            previewHoverReady = true;
            UpdatePreviewFullscreenButton();
        };
        PreviewFullscreenButton.Click += (_, _) => FullscreenRequested?.Invoke();
        Housing.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            void Toggle() => FullscreenRequested?.Invoke();
            if (CompleteDoubleTap is { } complete) complete(Housing, e, Toggle);
            else Toggle();
        };
        Housing.PointerEntered += PreviewSurface_PointerEntered;
        Housing.PointerExited += PreviewSurface_PointerExited;
        SurfaceContent.Tapped += PreviewSurface_Tapped;
        PreviewFullscreenButton.GotFocus += (_, _) => UpdatePreviewFullscreenButton();
        PreviewFullscreenButton.LostFocus += (_, _) => UpdatePreviewFullscreenButton();
        Unloaded += (_, _) => previewHoverTimer.Stop();
    }

    internal void SetFullscreen(bool value)
    {
        if (previewFullscreen != value) previewTouchControlsVisible = false;
        previewFullscreen = value;
        UpdatePreviewFullscreenButton();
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

    private void UpdatePreviewFullscreenButton()
    {
        var visible = !previewFullscreen && (previewHoverReady || previewTouchControlsVisible ||
            PreviewFullscreenButton.FocusState == FocusState.Keyboard);
        var opacity = visible ? 1 : 0;
        if (PreviewFullscreenButton.Opacity != opacity)
        {
            ApplyFullscreenButtonTransition();
            PreviewFullscreenButton.Opacity = opacity;
        }
        PreviewFullscreenButton.IsHitTestVisible = visible;
    }

    private bool glowAnimating;
    private bool fileDragActive;

    internal void ShowFileDrag(bool active)
    {
        fileDragActive = active;
        UpdateBezelBrush();
    }

    private void UpdateBezelBrush()
    {
        string key = fileDragActive ? "StudioAccentBrush" :
            PreviewRecFrameGlow.Visibility == Visibility.Visible ? "StudioRecBrush" : "StudioMonitorBezelBrush";
        Housing.BorderBrush = CaptureRack.App.StudioBrushes.Resolve(this, key);
    }

    internal void ShowRecording(bool active, bool animate)
    {
        PreviewRecTally.ShowRecording(active, animate);
        PreviewRecFrameGlow.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        UpdateBezelBrush();
        bool run = active && animate && CaptureRack.App.Controls.StudioFeedback.AnimationsEnabled;
        if (run == glowAnimating) return;
        glowAnimating = run;
        CaptureRack.App.Controls.StudioFeedback.SetRecordingOpacity(PreviewRecFrameGlow, run, .95f, .42f, 1300);
    }
}
