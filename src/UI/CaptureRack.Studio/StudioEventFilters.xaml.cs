using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioEventFilters : UserControl
{
    public StudioEventFilters() => InitializeComponent();

    internal event Action? Copied;

    internal void Bind(StudioEventList list)
    {
        var buttons = new[] { EventsFilterAllBtn, EventsFilterDropsBtn, EventsFilterSignalBtn };
        void Select(Button selected)
        {
            foreach (var button in buttons) StudioNavigation.ApplySegmentState(this, button, button == selected);
            list.SetFilter((string)selected.Tag);
        }
        foreach (var button in buttons) button.Click += (_, _) => Select(button);
        Select(EventsFilterAllBtn);
        CopyEventsButton.Click += (_, _) =>
        {
            if (list.Copy()) Copied?.Invoke();
        };
    }

    internal void ApplyLanguage(Func<string, string> labels)
    {
        EventsFilterAllBtn.Content = labels("FilterAll");
        EventsFilterDropsBtn.Content = labels("FilterDrops");
        EventsFilterSignalBtn.Content = labels("FilterSignal");
        ToolTipService.SetToolTip(CopyEventsButton, labels("CopyEvents"));
    }
}
