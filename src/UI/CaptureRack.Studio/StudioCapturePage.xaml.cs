using System.Numerics;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace CaptureRack.Studio;

public sealed partial class StudioCapturePage : Grid
{
    public StudioCapturePage() => InitializeComponent();

    private bool? compactFooter;

    internal void ArrangeFooter(double viewportWidth, bool rf, bool hasStorage = true)
    {
        var (compact, narrow, _, _) = StudioShellLayout.Footer(viewportWidth, rf);
        if (compactFooter != compact)
        {
            compactFooter = compact;
            FooterLayout.ArrangeTelemetry(FooterTelemetry, compact);
        }
        StatusFooter.FooterStorageButton.Visibility = hasStorage && !narrow ? Visibility.Visible : Visibility.Collapsed;
    }

    public UIElement Inspector { get => Workbench.Inspector; set => Workbench.Inspector = value; }
    public UIElement Options { get => StageGrid.Options; set => StageGrid.Options = value; }
    public UIElement LeftRail { get => StageGrid.LeftRail; set => StageGrid.LeftRail = value; }
    public UIElement RightRail { get => StageGrid.RightRail; set => StageGrid.RightRail = value; }
    public UIElement PictureDetail { get => StageGrid.PictureDetail; set => StageGrid.PictureDetail = value; }
    public FrameworkElement? OuterMeter { get => StageGrid.OuterMeter; set => StageGrid.OuterMeter = value; }
    public FrameworkElement? Overlay { get => StageGrid.Overlay; set => StageGrid.Overlay = value; }
    public bool HasPlaybackRow { get => StageGrid.HasPlaybackRow; set => StageGrid.HasPlaybackRow = value; }

    // The preview shortcut also controls file playback when the capture footer is hidden.
    internal bool TryInvokeTransport(StudioShortcut command) =>
        CaptureCommands.Transport.ShowPreview
            ? CaptureCommands.TryInvoke(command)
            : HasPlaybackRow && StageGrid.RfPlaybackBar.Playback.TryInvoke(command);

    internal void ApplyTransport(WorkspaceTransport state)
    {
        CaptureCommands.ApplyTransport(state);
        StudioCaptureCommands.SetHint(StageGrid.RfPlaybackBar.RfPlayPauseButtonHost, state.PreviewHint);
        StageGrid.RfPlaybackBar.RfPlayPauseButton.IsEnabled = state.PreviewEnabled;
    }

    internal void ArrangeMeter(bool rf)
    {
        Grid.SetColumnSpan(StageGrid.Toolbar, rf ? 2 : 1);
        Grid.SetRow(StereoMeter, rf ? 1 : 0);
        Grid.SetRowSpan(StereoMeter, rf ? 2 : 3);
    }

    internal void ShowMeter(WorkspacePresentation presentation, double width, bool rfAudio, bool fullscreen = false) =>
        StereoMeter.Visibility = !fullscreen && presentation.ShowsAudioMeter(width, rfAudio)
            ? Visibility.Visible : Visibility.Collapsed;

    // Navigation replaces the workbench above the current session's footer.
    public UIElement? Navigation
    {
        get;
        set
        {
            if (field != null) Children.Remove(field);
            if (value != null) Children.Insert(1, value);
            field = value;
        }
    }

    internal static void ShowPage(ActiveAppPage page, FrameworkElement workbench, FrameworkElement qc, FrameworkElement settings)
    {
        workbench.Visibility = page == ActiveAppPage.Capture ? Visibility.Visible : Visibility.Collapsed;
        qc.Visibility = page == ActiveAppPage.QcCenter ? Visibility.Visible : Visibility.Collapsed;
        settings.Visibility = page == ActiveAppPage.Settings ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool sweepAnimated;
    private double lastSweepTrackWidth;

    internal void ShowRecordingSweep(bool writing, bool animate)
    {
        RecordingSweepTrack.Visibility = writing ? Visibility.Visible : Visibility.Collapsed;
        bool run = writing && animate && CaptureRack.App.Controls.StudioFeedback.AnimationsEnabled;
        if (run == sweepAnimated) return;
        sweepAnimated = run;
        StartRecordingSweepAnimation();
    }

    internal void ShowRecordingTransition(string? text)
    {
        FooterFinalizingText.Text = text ?? "";
        FooterFinalizingSpinner.IsActive = text != null;
        FooterFinalizingPill.Visibility = text != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RecordingSweepTrack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sweepAnimated && Math.Abs(Math.Max(300, e.NewSize.Width) - lastSweepTrackWidth) >= 16)
            StartRecordingSweepAnimation();
    }

    private void StartRecordingSweepAnimation()
    {
        var beamVisual = ElementCompositionPreview.GetElementVisual(RecordingSweepBeam);
        beamVisual.StopAnimation(nameof(Visual.Offset));
        if (!sweepAnimated)
        {
            beamVisual.Offset = Vector3.Zero;
            lastSweepTrackWidth = 0;
            return;
        }

        var trackWidth = (float)Math.Max(300, RecordingSweepTrack.ActualWidth);
        lastSweepTrackWidth = trackWidth;
        var beamWidth = (float)RecordingSweepBeam.Width;
        var compositor = beamVisual.Compositor;
        var linear = compositor.CreateLinearEasingFunction();
        var sweep = compositor.CreateVector3KeyFrameAnimation();
        sweep.InsertKeyFrame(0f, new Vector3(-beamWidth, 0f, 0f));
        sweep.InsertKeyFrame(1f, new Vector3(trackWidth, 0f, 0f), linear);
        sweep.Duration = TimeSpan.FromMilliseconds(2100);
        sweep.IterationBehavior = AnimationIterationBehavior.Forever;
        beamVisual.StartAnimation(nameof(Visual.Offset), sweep);
    }
}
