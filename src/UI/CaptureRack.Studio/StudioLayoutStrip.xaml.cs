using CaptureRack.App.Views;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioLayoutStrip : UserControl
{
    public StudioLayoutStrip() => InitializeComponent();

    private StudioLayoutSelection? Selection { get; set; }

    internal static void Bind(StudioLayoutSelection selection, SettingsView settings, params StudioCapturePage[] pages)
    {
        settings.DefaultLayoutChanged += (_, tag) =>
            selection.Select(tag == "Focus" ? WorkspaceLayoutMode.Focus : WorkspaceLayoutMode.Split);
        foreach (var page in pages)
        {
            page.StageGrid.Toolbar.LayoutSegmentTrack.Selection = selection;
            page.StageGrid.Deck.SplitRightSwitcher.Selection = selection;
            page.StageGrid.Viewport.RatioCommitted += selection.CommitRatio;
        }
    }

    private void Choose(object sender, RoutedEventArgs _)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<WorkspaceLayoutMode>(tag, out var mode))
            Selection?.Select(mode);
    }

    internal void ApplyLanguage(Func<string, string> label)
    {
        LayoutFocusLabel.Text = label("LayoutFocus");
        LayoutSplitLabel.Text = label("LayoutSplit");
        LayoutScopesLabel.Text = label("ScopesTab");
        LayoutSpectrumLabel.Text = label("SpectrumTab");
        LayoutEventsLabel.Text = label("EventsTab");
    }

    internal void ShowAvailable(WorkspacePresentation presentation)
    {
        foreach (var button in new[] { LayoutFocusBtn, LayoutSplitBtn, LayoutScopesBtn, LayoutSpectrumBtn, LayoutEventsBtn })
            button.Visibility = presentation.OffersLayout(Enum.Parse<WorkspaceLayoutMode>((string)button.Tag))
                ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SetActive(WorkspaceLayoutMode mode)
    {
        foreach (var button in new[] { LayoutFocusBtn, LayoutSplitBtn, LayoutScopesBtn, LayoutSpectrumBtn, LayoutEventsBtn })
            StudioNavigation.ApplySegmentState(this, button, Equals(button.Tag, mode.ToString()));
    }
}
