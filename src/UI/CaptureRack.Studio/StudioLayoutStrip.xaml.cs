using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioLayoutStrip : UserControl
{
    public StudioLayoutStrip() => InitializeComponent();

    internal event RoutedEventHandler? Selected;
    private void Choose(object sender, RoutedEventArgs args) => Selected?.Invoke(sender, args);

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
