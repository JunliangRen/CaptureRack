using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace CaptureRack.Studio;

public sealed partial class StudioMonitorStage : Grid
{
    private double ratio = StudioSplitLayout.DefaultRatio;
    private uint? dragPointer;
    private double dragStartY;
    private double dragStartRatio;

    public StudioMonitorStage() => InitializeComponent();
    public UIElement LeftRail { get => (UIElement)LeftSlot.Content; set => LeftSlot.Content = value; }
    public UIElement PictureDetail { get => (UIElement)PictureDetailSlot.Content; set => PictureDetailSlot.Content = value; }
    public UIElement Instruments { get => (UIElement)InstrumentSlot.Content; set => InstrumentSlot.Content = value; }
    public UIElement RightRail { get => (UIElement)RightSlot.Content; set => RightSlot.Content = value; }
    internal event Action<double>? RatioCommitted;

    internal void ArrangeContent(bool picture, bool instruments, double requestedRatio)
    {
        bool split = picture && instruments;
        if (!split && dragPointer != null)
        {
            dragPointer = null;
            SplitResizeHandle.ReleasePointerCaptures();
        }
        if (dragPointer == null) ratio = StudioSplitLayout.Normalize(requestedRatio);
        PictureSlot.Visibility = picture ? Visibility.Visible : Visibility.Collapsed;
        SetHeight(PictureRow, picture ? new GridLength(split ? ratio : 1, GridUnitType.Star) : new GridLength(0));
        SetHeight(InstrumentRow, instruments ? new GridLength(split ? 1 - ratio : 1, GridUnitType.Star) : new GridLength(0));
        SetHeight(DividerRow, split ? GridLength.Auto : new GridLength(0));
        SplitResizeHandle.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void SetHeight(RowDefinition row, GridLength value)
    {
        if (row.Height != value) row.Height = value;
    }

    private void BeginDrag(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (dragPointer != null || !point.Properties.IsLeftButtonPressed || !SplitResizeHandle.CapturePointer(e.Pointer)) return;
        dragPointer = e.Pointer.PointerId;
        dragStartY = point.Position.Y;
        dragStartRatio = ratio;
    }

    private void MoveDivider(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != dragPointer) return;
        ratio = StudioSplitLayout.Drag(dragStartRatio, ActualHeight - SplitResizeHandle.ActualHeight, e.GetCurrentPoint(this).Position.Y - dragStartY);
        ArrangeContent(true, true, ratio);
    }

    private void FinishDrag(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != dragPointer) return;
        MoveDivider(sender, e);
        dragPointer = null;
        SplitResizeHandle.ReleasePointerCapture(e.Pointer);
        if (ratio != dragStartRatio) RatioCommitted?.Invoke(ratio);
    }

    private void CancelDrag(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != dragPointer) return;
        dragPointer = null;
        ArrangeContent(true, true, dragStartRatio);
    }

    private void ResetDivider(object sender, DoubleTappedRoutedEventArgs e)
    {
        dragPointer = null;
        SplitResizeHandle.ReleasePointerCaptures();
        ArrangeContent(true, true, StudioSplitLayout.DefaultRatio);
        RatioCommitted?.Invoke(ratio);
        e.Handled = true;
    }

    internal void Localize(string hint) => ToolTipService.SetToolTip(SplitResizeHandle, hint);
    private void EnterDivider(object sender, PointerRoutedEventArgs e) => Grip.Background = StudioBrushes.Resolve(this, "StudioAccentBrush");
    private void LeaveDivider(object sender, PointerRoutedEventArgs e) => Grip.Background = StudioBrushes.Resolve(this, "StudioHairlineBrush");
}
