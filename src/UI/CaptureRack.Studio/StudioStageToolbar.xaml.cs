using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioStageToolbar : Grid
{
    public StudioStageToolbar()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ArrangeOptions();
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
        bool wrap = canWrap && ActualWidth is > 0 and < 940;
        SetRow(StageOptionsScroll, wrap ? 1 : 0);
        SetColumn(StageOptionsScroll, wrap ? 0 : 1);
        SetColumnSpan(StageOptionsScroll, wrap ? 2 : 1);
        StageOptionsScroll.HorizontalAlignment = wrap ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
    }
}
