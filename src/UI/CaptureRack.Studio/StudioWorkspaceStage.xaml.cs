using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioWorkspaceStage : Grid
{
    public StudioWorkspaceStage() => InitializeComponent();

    internal void ShowSourceInformation(UIElement? information)
    {
        SourceInformation.Content = information;
        SourceInformation.Visibility = information == null ? Visibility.Collapsed : Visibility.Visible;
        Viewport.Visibility = information == null ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ShowAvailableLayouts(WorkspacePresentation presentation)
    {
        Toolbar.LayoutSegmentTrack.ShowAvailable(presentation);
        Deck.SplitRightSwitcher.ShowAvailable(presentation);
    }

    internal void ApplyLayout(WorkspaceLayout layout, double splitRatio)
    {
        Toolbar.LayoutSegmentTrack.SetActive(layout.Mode);
        Deck.Apply(layout);
        Viewport.MonitorPicture.Housing.Visibility = layout.ShowsPreview ? Visibility.Visible : Visibility.Collapsed;
        Viewport.ArrangeContent(layout.ShowsPreview, layout.ShowsInstruments, splitRatio);
    }

    public UIElement Options { get => Toolbar.Options; set => Toolbar.Options = value; }
    public UIElement LeftRail { get => Viewport.LeftRail; set => Viewport.LeftRail = value; }
    public UIElement RightRail { get => Viewport.RightRail; set => Viewport.RightRail = value; }
    public UIElement PictureDetail { get => Viewport.PictureDetail; set => Viewport.PictureDetail = value; }

    // The native meter spans the toolbar and timeline. Source overlays share the picture row.
    public FrameworkElement? Overlay
    {
        get;
        set { Replace(field, value, 1); field = value; }
    }

    public bool HasPlaybackRow
    {
        get => RowDefinitions.Count == 3;
        set
        {
            if (value == HasPlaybackRow) return;
            if (value)
            {
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                SetRow(RfPlaybackBar, 2);
            }
            else
            {
                SetRow(RfPlaybackBar, 0);
                RowDefinitions.RemoveAt(2);
            }
            RfPlaybackBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public FrameworkElement? OuterMeter
    {
        get;
        set
        {
            if (value != null && ColumnDefinitions.Count == 0)
            {
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                ColumnSpacing = 8;
            }
            if (value != null) { SetColumn(value, 1); SetRowSpan(value, 3); }
            Replace(field, value, 0);
            if (value == null) { ColumnDefinitions.Clear(); ColumnSpacing = 0; }
            field = value;
        }
    }

    private void Replace(FrameworkElement? previous, FrameworkElement? next, int row)
    {
        if (previous != null) Children.Remove(previous);
        if (next == null) return;
        SetRow(next, row);
        Children.Add(next);
    }
}
