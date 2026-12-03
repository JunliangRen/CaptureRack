using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioCapturePage : Grid
{
    public StudioCapturePage() => InitializeComponent();

    public UIElement Inspector { get => Workbench.Inspector; set => Workbench.Inspector = value; }
    public UIElement Options { get => StageGrid.Options; set => StageGrid.Options = value; }
    public UIElement LeftRail { get => StageGrid.LeftRail; set => StageGrid.LeftRail = value; }
    public UIElement RightRail { get => StageGrid.RightRail; set => StageGrid.RightRail = value; }
    public UIElement PictureDetail { get => StageGrid.PictureDetail; set => StageGrid.PictureDetail = value; }
    public FrameworkElement? OuterMeter { get => StageGrid.OuterMeter; set => StageGrid.OuterMeter = value; }
    public FrameworkElement? Overlay { get => StageGrid.Overlay; set => StageGrid.Overlay = value; }
    public bool HasPlaybackRow { get => StageGrid.HasPlaybackRow; set => StageGrid.HasPlaybackRow = value; }

    internal void ArrangeMeter(bool rf)
    {
        Grid.SetColumnSpan(StageGrid.Toolbar, rf ? 2 : 1);
        Grid.SetRow(StereoMeter, rf ? 1 : 0);
        Grid.SetRowSpan(StereoMeter, rf ? 2 : 3);
    }

    internal void ShowMeter(WorkspacePresentation presentation, double width, bool rfAudio, bool fullscreen = false) =>
        StereoMeter.Visibility = !fullscreen && presentation.ShowsAudioMeter(width, rfAudio)
            ? Visibility.Visible : Visibility.Collapsed;

    // The native host overlays QC/settings above capture and can show clip finalization in the footer.
    public UIElement? Navigation
    {
        get;
        set { Replace(Children, field, value, 1); field = value; }
    }

    public UIElement? Finalizing
    {
        get;
        set { Replace(Commands.Children, field, value, 1); field = value; }
    }

    public UIElement? RecordingIndicator
    {
        get;
        set { Replace(CaptureFooter.Children, field, value, 0); field = value; }
    }

    private static void Replace(UIElementCollection children, UIElement? previous, UIElement? next, int index)
    {
        if (previous != null) children.Remove(previous);
        if (next != null) children.Insert(index, next);
    }
}
