using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioSplitInstrumentPicker : UserControl
{
    public StudioSplitInstrumentPicker() => InitializeComponent();
    internal event Action<SplitSecondaryInstrument>? Selected;
    private void Select_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<SplitSecondaryInstrument>(tag, out var choice))
            Selected?.Invoke(choice);
    }

    internal void ApplyLanguage(Func<string, string> label)
    {
        SplitVectorBtn.Content = label("VectorShort");
        SplitSpectrumBtn.Content = label("SpectrumTab");
        SplitEventsBtn.Content = label("EventsTab");
    }

    internal void SetActive(SplitSecondaryInstrument choice)
    {
        StudioNavigation.ApplySegmentState(this, SplitVectorBtn, choice == SplitSecondaryInstrument.Vector);
        StudioNavigation.ApplySegmentState(this, SplitSpectrumBtn, choice == SplitSecondaryInstrument.Spectrum);
        StudioNavigation.ApplySegmentState(this, SplitEventsBtn, choice == SplitSecondaryInstrument.Events);
    }
}
