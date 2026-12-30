using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.Studio;

public sealed partial class StudioHeader : Grid
{
    private double viewportWidth;

    public StudioHeader()
    {
        InitializeComponent();
        Navigation.SizeChanged += (_, _) => UpdateCaptionLimit();
        TitleBarActions.SizeChanged += (_, _) => UpdateCaptionLimit();
    }

    // The host supplies the client width and any system caption buttons inside it, both in DIPs.
    internal void ArrangeHeader(double width, double rightInset = 0)
    {
        viewportWidth = width;
        if (TitleBarRightInset.Width.Value != rightInset) TitleBarRightInset.Width = new GridLength(rightInset);
        var (brand, caption, limit) = HeaderLayout();
        Navigation.ShowBrand(brand);
        ConfigurationSummary.Visibility = caption ? Visibility.Visible : Visibility.Collapsed;
        ConfigurationSummary.MaxWidth = limit;
    }

    private (bool Brand, bool Caption, double CaptionLimit) HeaderLayout() =>
        StudioShellLayout.Header(viewportWidth, Padding.Left, Navigation.ActualWidth,
            TitleBarActions.ActualWidth + TitleBarActions.Margin.Right, TitleBarRightInset.Width.Value);

    private void UpdateCaptionLimit() => ConfigurationSummary.MaxWidth = HeaderLayout().CaptionLimit;

    internal void BindNavigation(Action<ActiveAppPage> selectWorkspace, Action toggleSettings)
    {
        Navigation.Capture.Click += (_, _) => selectWorkspace(ActiveAppPage.Capture);
        Navigation.QualityControl.Click += (_, _) => selectWorkspace(ActiveAppPage.QcCenter);
        OpenSettingsButton.Click += (_, _) => toggleSettings();
    }

    internal void ApplyLanguage(Func<string, string> localize, params StudioCapturePage[] pages)
    {
        Navigation.SetLabels(localize("CaptureModeTab"), localize("QcCenterTab"));
        var settings = localize("Settings");
        AutomationProperties.SetName(OpenSettingsButton, settings);
        ToolTipService.SetToolTip(OpenSettingsButton, settings);
        ToolTipService.SetToolTip(ToggleInspectorButton, localize("Capture"));
        foreach (var page in pages)
        {
            ToolTipService.SetToolTip(page.Workbench.PinInspectorButton, localize("PinInspector"));
            ToolTipService.SetToolTip(page.Workbench.CloseInspectorButton, localize("CloseInspector"));
        }
    }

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

    private StudioSourceRack? rack;

    internal void ShowSources(IReadOnlyList<StudioSource> sources, string selectedId, bool writing, bool canSwitch,
        Func<string, string> localize, Func<StudioSource, bool>? nativeAvailable = null, bool refresh = false)
    {
        if (SourceRackList.IsEnabled != canSwitch)
        {
            SourceRackList.IsEnabled = canSwitch;
            SourceRackLockNotice.Visibility = canSwitch ? Visibility.Collapsed : Visibility.Visible;
        }
        if (!refresh && rack?.Current.Source.Id == selectedId && rack.Current.Writing == writing) return;

        rack = StudioSourceRack.Create(sources, selectedId, writing, localize, nativeAvailable);
        ConfigurationSummary.Text = rack.Current.Name;
        QuickSourceIcon.Glyph = rack.Current.Source.Icon;
        AutomationProperties.SetName(QuickSourceButton, rack.AccessibleName);
        SourceRackHeading.Text = localize("SourceRackHeading");
        SourceRackLockNotice.Text = localize("SourceRackLockedNotice");
        SourceRackList.ItemsSource = rack.Items.Select(SourceRow).ToArray();
    }

    private SourceRackRow SourceRow(StudioSourceItem item)
    {
        var (source, name, subtitle, badge, writing, selected) = item;
        Brush Brush(string key) => CaptureRack.App.StudioBrushes.Resolve(this, key);
        return new(source.Id, source.Icon, name, subtitle, badge ?? "", badge == null ? Visibility.Collapsed : Visibility.Visible,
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
