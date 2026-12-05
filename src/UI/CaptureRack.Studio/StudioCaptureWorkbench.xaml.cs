using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioCaptureWorkbench : UserControl
{
    private InspectorFeedback feedback;

    public StudioCaptureWorkbench()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => ApplyNoticeBrushes();
    }

    internal void ShowInspectorNotice(InspectorFeedback value)
    {
        if (value == feedback) return;
        feedback = value;
        InspectorNotice.Visibility = value.Message is null ? Visibility.Collapsed : Visibility.Visible;
        InspectorNoticeText.Text = value.Message ?? "";
        InspectorNoticeIcon.Glyph = value.Warning ? "\uE7BA" : "\uE946";
        ApplyNoticeBrushes();
    }

    private void ApplyNoticeBrushes()
    {
        if (feedback.Message is null) return;
        InspectorNotice.Background = CaptureRack.App.StudioBrushes.Resolve(this,
            feedback.Warning ? "StudioCautionSoftBrush" : "StudioInfoSoftBrush");
        InspectorNoticeIcon.Foreground = InspectorNotice.BorderBrush = CaptureRack.App.StudioBrushes.Resolve(this,
            feedback.Warning ? "StudioCautionBrush" : "StudioInfoBrush");
    }

    public UIElement Stage
    {
        get => (UIElement)StageHost.Content;
        set => StageHost.Content = value;
    }

    public UIElement Inspector
    {
        get => (UIElement)InspectorHost.Content;
        set => InspectorHost.Content = value;
    }

    internal void ArrangeInspector(InspectorLayout layout)
    {
        var dock = layout.Docked;
        var overlay = layout.Overlay;
        PinInspectorButton.Visibility = layout.CanDock ? Visibility.Visible : Visibility.Collapsed;
        PinInspectorIcon.Glyph = layout.Pinned ? "\uE840" : "\uE718";
        Workspace.InspectorColumn.Width = dock ? GridLength.Auto : new GridLength(0);
        Grid.SetColumn(InspectorPanel, dock ? 1 : 0);
        Grid.SetColumnSpan(InspectorPanel, dock ? 1 : 2);
        InspectorPanel.HorizontalAlignment = dock ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        InspectorPanel.Visibility = dock || overlay ? Visibility.Visible : Visibility.Collapsed;
        InspectorScrim.Visibility = !dock && overlay ? Visibility.Visible : Visibility.Collapsed;
    }
}
