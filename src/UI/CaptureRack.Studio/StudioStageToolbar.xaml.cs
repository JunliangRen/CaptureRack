using CaptureRack.App;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioStageToolbar : Grid
{
    public StudioStageToolbar()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ArrangeOptions();
        LayoutSegmentTrack.SizeChanged += (_, _) => ArrangeOptions();
        OptionsPanel.SizeChanged += (_, _) => ArrangeOptions();
    }

    internal string SignalDotKey { get; private set; } = "StudioTextMutedBrush";

    internal void ShowSignal((string DotKey, string LabelKey, string SoftKey) badge, Func<string, string> label)
    {
        SignalDotKey = badge.DotKey;
        StageSignalDot.Fill = StudioBrushes.Resolve(this, badge.DotKey);
        StageSignalText.Text = label(badge.LabelKey);
        StageSignalBadge.Background = StudioBrushes.Resolve(this, badge.SoftKey);
    }

    public UIElement Options
    {
        get => (UIElement)MonitorBarSlot.Content;
        set => MonitorBarSlot.Content = value;
    }

    private bool canWrap;
    public bool CanWrapOptions
    {
        get => canWrap;
        set { canWrap = value; ArrangeOptions(); }
    }

    private void ArrangeOptions()
    {
        if (LayoutScroll == null || StageOptionsScroll == null) return;
        bool wrap = canWrap && ActualWidth > 0 &&
            LayoutSegmentTrack.ActualWidth + ColumnSpacing + OptionsPanel.ActualWidth > ActualWidth + 1;
        SetColumnSpan(LayoutScroll, wrap ? 2 : 1);
        SetRow(StageOptionsScroll, wrap ? 1 : 0);
        SetColumn(StageOptionsScroll, wrap ? 0 : 1);
        SetColumnSpan(StageOptionsScroll, wrap ? 2 : 1);
        StageOptionsScroll.HorizontalAlignment = wrap ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
    }
}
