using System.Runtime.InteropServices;
using CaptureRack.Monitoring.Video;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.App.Views;

internal sealed partial class FullscreenPreviewWindow : Window
{
    private Image PreviewImage => PictureLayers.Picture;
    private Grid SafeAreaOverlay => PictureLayers.Guides;
    private Grid Ntsc480GuideOverlay => PictureLayers.Crop;
    private Border Ntsc480TopShade => PictureLayers.TopBand;
    private Border Ntsc480BottomShade => PictureLayers.BottomBand;

    private Studio.StudioFullscreenCommands Commands => MiniBar.Commands;
    private double aspectRatio = 4d / 3;
    private bool showSafeArea;
    private bool showNtsc480Guide;
    private PreviewRaster? cropGuide;
    private bool hasFrame;
    private bool closingProgrammatically;
    private bool exitQueued;
    private bool recAnimationActive;

    public Image PreviewImageControl => PreviewImage;
    public event EventHandler? ExitRequested;
    public event EventHandler? TogglePreviewRequested;
    public event EventHandler? ToggleRecordRequested;
    public event EventHandler? ToggleAudioMonitorRequested;
    public event EventHandler? SwitchDisplayRequested;
    public event EventHandler<bool>? StepFieldRequested;

    internal Studio.StudioFullscreenCommands Transport => Commands;

    private void InitializeControls()
    {
        InitializeComponent();
        Commands.PlaybackButton.Click += PlaybackButton_Click;
        Commands.StepBackButton.Click += StepBackButton_Click;
        Commands.StepForwardButton.Click += StepForwardButton_Click;
        Commands.AudioMuteButton.Click += AudioMuteButton_Click;
        Commands.RecordButton.Click += RecordButton_Click;
        Commands.SwitchDisplayButton.Click += SwitchDisplayButton_Click;
        Commands.ExitButton.Click += ExitButton_Click;
        AppWindow.Closing += OnAppWindowClosing;
    }

    public void ShowWithFade()
    {
        PreviewSurface.Opacity = 1;
        Activate();
        UpdateSurfaceLayout();
        MiniBar.SetActive(true);
    }

    public void CloseCleanly()
    {
        closingProgrammatically = true;
        AppWindow.Closing -= OnAppWindowClosing;
        MiniBar.SetActive(false);
        SetRecordingTally(active: false);
        PreviewImage.Source = null;
        try
        {
            Close();
        }
        catch (COMException)
        {
        }
    }

    public void SetPreviewImage(ImageSource? source, bool frameAvailable)
    {
        if (!ReferenceEquals(PreviewImage.Source, source))
            PreviewImage.Source = source;
        if (frameAvailable && PlaceholderSpinner.IsActive)
        {
            PlaceholderSpinner.IsActive = false;
            PlaceholderSpinner.Visibility = Visibility.Collapsed;
            PlaceholderIcon.Visibility = Visibility.Visible;
        }
        if (hasFrame != frameAvailable)
        {
            hasFrame = frameAvailable;
            UpdateOverlayVisibility();
        }
    }

    public void UpdatePlaceholder(string text, bool waitingSpinner)
    {
        if (PlaceholderText.Text != text)
            PlaceholderText.Text = text;
        var showSpinner = waitingSpinner && !hasFrame;
        PlaceholderSpinner.IsActive = showSpinner;
        PlaceholderSpinner.Visibility = showSpinner ? Visibility.Visible : Visibility.Collapsed;
        PlaceholderIcon.Visibility = showSpinner ? Visibility.Collapsed : Visibility.Visible;
        UpdateOverlayVisibility();
    }

    public void UpdateGeometry(double newAspectRatio, bool safeArea, bool ntsc480Guide, PreviewRaster? guide = null)
    {
        var aspectChanged = Math.Abs(aspectRatio - newAspectRatio) > 0.0001;
        aspectRatio = newAspectRatio;
        showSafeArea = safeArea;
        showNtsc480Guide = ntsc480Guide;
        cropGuide = guide ?? (ntsc480Guide ? PreviewRaster.Ntsc486Reference : null);
        if (aspectChanged || double.IsNaN(PreviewSurface.Width) || PreviewSurface.Width <= 0)
            UpdateSurfaceLayout();
        UpdateOverlayVisibility();
    }

    internal void UpdateTransportTooltips(string? preview, string? record)
    {
        if (!Equals(ToolTipService.GetToolTip(Commands.PlaybackButtonHost), preview))
            ToolTipService.SetToolTip(Commands.PlaybackButtonHost, preview);
        if (!Equals(ToolTipService.GetToolTip(Commands.RecordButtonHost), record))
            ToolTipService.SetToolTip(Commands.RecordButtonHost, record);
    }

    public void UpdateClockText(string clockText) => Commands.UpdateClockText(clockText);

    public void UpdateChrome(
        string previewAccessibleName,
        string statusText,
        string signalDotBrushKey,
        bool recordingActive,
        bool finalizing,
        string clockText,
        bool showClock,
        bool showRecordButton,
        bool recordEnabled,
        string recordLabel,
        Style recordStyle,
        string exitLabel,
        bool showAudioMute = false,
        bool audioMonitorActive = false,
        string audioMuteTooltip = "",
        string? audioRouteBadge = null,
        bool showPlaybackButton = false,
        bool playbackPlaying = false,
        bool playbackEnabled = false,
        string playbackLabel = "",
        bool showFieldStep = false,
        bool fieldStepEnabled = false,
        string stepBackTooltip = "",
        string stepForwardTooltip = "",
        bool showSwitchDisplay = false,
        string switchDisplayTooltip = "")
    {
        AutomationProperties.SetName(PreviewImage, previewAccessibleName);
        Commands.UpdateChrome(statusText, signalDotBrushKey, recordingActive, finalizing, clockText, showClock,
            showRecordButton, recordEnabled, recordLabel, recordStyle, exitLabel, showAudioMute, audioMonitorActive,
            audioMuteTooltip, audioRouteBadge, showPlaybackButton, playbackPlaying, playbackEnabled, playbackLabel,
            showFieldStep, fieldStepEnabled, stepBackTooltip, stepForwardTooltip, showSwitchDisplay, switchDisplayTooltip);
        SetRecordingTally(recordingActive);
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (closingProgrammatically)
            return;

        args.Cancel = true;
        if (exitQueued)
            return;
        exitQueued = true;
        DispatcherQueue.TryEnqueue(() => ExitRequested?.Invoke(this, EventArgs.Empty));
    }

    private void UpdateSurfaceLayout()
    {
        var surface = PreviewGeometry.FitSurface(RootCanvas.ActualWidth, RootCanvas.ActualHeight, aspectRatio, padding: 0);
        if (surface.Width <= 0 || surface.Height <= 0)
            return;

        PreviewSurface.Width = surface.Width;
        PreviewSurface.Height = surface.Height;
        SetSurfaceCenter(surface.Width, surface.Height);
        UpdateNtsc480GuideLayout();
    }

    private void UpdateOverlayVisibility()
    {
        PreviewPlaceholder.Visibility = hasFrame ? Visibility.Collapsed : Visibility.Visible;
        SafeAreaOverlay.Visibility = hasFrame && showSafeArea ? Visibility.Visible : Visibility.Collapsed;
        UpdateNtsc480GuideLayout();
    }

    private void UpdateNtsc480GuideLayout()
    {
        var guides = PreviewGeometry.MeasureGuides(PreviewSurface.Width, PreviewSurface.Height, cropGuide);
        var (left, top, right, bottom) = guides.ActiveInsets;
        SafeAreaOverlay.Margin = new Thickness(left, top, right, bottom);

        var show = hasFrame && showNtsc480Guide;
        Ntsc480GuideOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && guides.CanDrawCrop)
        {
            Ntsc480TopShade.Height = guides.CropHeights.Top;
            Ntsc480BottomShade.Height = guides.CropHeights.Bottom;
        }
    }

    internal void SetRecordingTally(bool active)
    {
        RecTally.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (recAnimationActive == active)
            return;
        recAnimationActive = active;

        AnimateTally(active);
    }

    partial void SetSurfaceCenter(double width, double height);
    partial void AnimateTally(bool active);

    private void RootCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSurfaceLayout();

    private void RecordButton_Click(object sender, RoutedEventArgs e) => ToggleRecordRequested?.Invoke(this, EventArgs.Empty);

    private void PlaybackButton_Click(object sender, RoutedEventArgs e) => TogglePreviewRequested?.Invoke(this, EventArgs.Empty);

    private void StepBackButton_Click(object sender, RoutedEventArgs e) => StepFieldRequested?.Invoke(this, false);

    private void StepForwardButton_Click(object sender, RoutedEventArgs e) => StepFieldRequested?.Invoke(this, true);

    private void AudioMuteButton_Click(object sender, RoutedEventArgs e) => ToggleAudioMonitorRequested?.Invoke(this, EventArgs.Empty);

    private void SwitchDisplayButton_Click(object sender, RoutedEventArgs e) => SwitchDisplayRequested?.Invoke(this, EventArgs.Empty);

    private void ExitButton_Click(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);

    private void SpacePlayPause_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (RootCanvas.XamlRoot is { } xamlRoot && FocusManager.GetFocusedElement(xamlRoot) is Button)
            return;
        if (Commands.PlaybackButton.Visibility == Visibility.Visible && Commands.PlaybackButton.IsEnabled)
        {
            TogglePreviewRequested?.Invoke(this, EventArgs.Empty);
            args.Handled = true;
        }
    }

    private void StepPrev_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Commands.StepBackButton.Visibility == Visibility.Visible && Commands.StepBackButton.IsEnabled)
        {
            StepFieldRequested?.Invoke(this, false);
            args.Handled = true;
        }
    }

    private void StepNext_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Commands.StepForwardButton.Visibility == Visibility.Visible && Commands.StepForwardButton.IsEnabled)
        {
            StepFieldRequested?.Invoke(this, true);
            args.Handled = true;
        }
    }

    private void ExitFullscreen_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ExitRequested?.Invoke(this, EventArgs.Empty);
        args.Handled = true;
    }

    private void TogglePreview_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        TogglePreviewRequested?.Invoke(this, EventArgs.Empty);
        args.Handled = true;
    }

    private void ToggleRecord_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ToggleRecordRequested?.Invoke(this, EventArgs.Empty);
        args.Handled = true;
    }

    private void ToggleAudioMonitor_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ToggleAudioMonitorRequested?.Invoke(this, EventArgs.Empty);
        args.Handled = true;
    }
}
