using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.Studio;

public sealed partial class StudioHeader : Grid
{
    public StudioHeader() => InitializeComponent();

    internal void ShowPage(ActiveAppPage page)
    {
        Navigation.SetActive(page == ActiveAppPage.Capture, page == ActiveAppPage.QcCenter);
        var background = page == ActiveAppPage.Settings
            ? CaptureRack.App.StudioBrushes.Resolve(this, "StudioSegmentActiveBrush")
            : CaptureRack.App.StudioBrushes.Transparent;
        if (!ReferenceEquals(OpenSettingsButton.Background, background)) OpenSettingsButton.Background = background;
    }

    internal void ShowSourceIndicator(string brushKey)
    {
        var brush = CaptureRack.App.StudioBrushes.Resolve(this, brushKey);
        if (!ReferenceEquals(QuickSourceDot.Fill, brush)) QuickSourceDot.Fill = brush;
    }

    internal SourceRackRow SourceRow(string id, string icon, string name, string subtitle, string? badge, bool writing, bool selected)
    {
        Brush Brush(string key) => CaptureRack.App.StudioBrushes.Resolve(this, key);
        return new(id, icon, name, subtitle, badge ?? "", badge == null ? Visibility.Collapsed : Visibility.Visible,
            Brush(writing ? "StudioRecSoftBrush" : "StudioCardBrush"), Brush(writing ? "StudioRecTextBrush" : "StudioTextMutedBrush"),
            Brush(selected ? "StudioAccentSoftBrush" : "StudioPanelSecondaryBrush"),
            Brush(selected ? "StudioAccentBrush" : "StudioHairlineBrush"), Brush(selected ? "StudioAccentBrush" : "StudioTextSecondaryBrush"));
    }

    internal void BindInspector(StudioWindowCommands commands, params StudioCapturePage[] pages)
    {
        ToggleInspectorButton.Click += (_, _) => commands.ToggleInspector();
        foreach (var page in pages)
        {
            page.StatusFooter.OpenInspectorFromFooterRequested += (_, _) => commands.OpenInspector();
            page.Workbench.PinInspectorButton.Click += (_, _) => commands.ChangeInspector(InspectorAction.Pin);
            page.Workbench.CloseInspectorButton.Click += (_, _) => commands.ChangeInspector(InspectorAction.Close);
            page.Workbench.InspectorScrim.Tapped += (_, _) => commands.ChangeInspector(InspectorAction.Dismiss);
        }
    }

    internal void SetInspectorOpen(bool open) => ToggleInspectorButton.Background = open
        ? CaptureRack.App.StudioBrushes.Resolve(this, "StudioSegmentActiveBrush")
        : CaptureRack.App.StudioBrushes.Transparent;

    internal void SetRackAvailability(bool canSwitch)
    {
        SourceRackList.IsEnabled = canSwitch;
        SourceRackLockNotice.Visibility = canSwitch ? Visibility.Collapsed : Visibility.Visible;
    }

    internal event Action<string>? SourceSelected;

    private void SelectSource(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string source })
        {
            SourceRackFlyout.Hide();
            SourceSelected?.Invoke(source);
        }
    }
}

internal sealed record SourceRackRow(
        string BackendId,
        string IconGlyph,
        string Name,
        string Subtitle,
        string BadgeText,
        Visibility BadgeVisibility,
        Brush BadgeBackground,
        Brush BadgeForeground,
        Brush CardBackground,
        Brush CardBorder,
        Brush IconForeground);
