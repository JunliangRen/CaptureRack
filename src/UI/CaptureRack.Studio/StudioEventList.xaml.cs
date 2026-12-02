using System.Globalization;
using CaptureRack.App;
using CaptureRack.DeckLink;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace CaptureRack.Studio;

public sealed partial class StudioEventList : UserControl
{
    private IReadOnlyList<CaptureEvent>? events;
    private string filter = "All";
    private Func<string, string> labels = key => key;
    private CultureInfo culture = CultureInfo.CurrentCulture;

    public StudioEventList() => InitializeComponent();

    internal void Show(IReadOnlyList<CaptureEvent>? items, Func<string,string> localize, CultureInfo format)
    {
        events = items;
        labels = localize;
        culture = format;
        Render();
    }

    internal void SetFilter(string tag)
    {
        filter = tag;
        Render();
    }

    internal bool Copy()
    {
        if (events is not { Count: > 0 }) return false;
        var package = new DataPackage();
        package.SetText(string.Join(Environment.NewLine, events.Select(item => $"{item.TimeLabel}\t{Describe(item)}")));
        Clipboard.SetContent(package);
        return true;
    }

    private void Render()
    {
        var rows = events?.Where(item => filter switch
        {
            "Drops" => item.Kind is CaptureEventKind.FrameGap or CaptureEventKind.TimestampRegression,
            "Signal" => item.Kind is CaptureEventKind.NoInputAtStart or CaptureEventKind.SignalLost or CaptureEventKind.SignalRestored,
            _ => true
        }).Select(item => new EventRow(item.TimeLabel, Describe(item), EventAccentBrush(item.Kind))).ToArray();
        bool any = rows is { Length: > 0 };
        EventsSummary.Text = labels("EventsEmpty");
        EventsEmptyState.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        EventList.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        EventList.ItemsSource = rows;
    }

    private sealed record EventRow(string TimeLabel, string Description, Brush AccentBrush);

    private string Describe(CaptureEvent item) => item.Kind switch
    {
        CaptureEventKind.TimestampRegression => labels("EventTimestampRegression"),
        CaptureEventKind.FrameGap => string.Format(culture, labels("EventFrameGap"), item.MissingFrames),
        CaptureEventKind.NoInputAtStart => labels("EventNoInputAtStart"),
        CaptureEventKind.SignalLost => labels("EventSignalLost"),
        CaptureEventKind.SignalRestored when item.SignalLossDuration is { } duration =>
            string.Format(culture, labels("EventLockRestoredWithDuration"), duration.TotalSeconds),
        CaptureEventKind.SignalRestored => labels("EventSignalRestored"),
        _ => item.Description
    };

    private Brush EventAccentBrush(CaptureEventKind kind) => kind switch
    {
        CaptureEventKind.TimestampRegression or CaptureEventKind.FrameGap => StudioBrushes.Resolve(this, "StudioDangerBrush"),
        CaptureEventKind.NoInputAtStart or CaptureEventKind.SignalLost => StudioBrushes.Resolve(this, "StudioCautionBrush"),
        CaptureEventKind.SignalRestored => StudioBrushes.Resolve(this, "StudioSignalLockBrush"),
        _ => StudioBrushes.Resolve(this, "StudioInfoBrush")
    };

}
