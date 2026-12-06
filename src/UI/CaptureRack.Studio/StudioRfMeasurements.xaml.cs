using System.Globalization;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfMeasurements : UserControl
{
    public StudioRfMeasurements() => InitializeComponent();

    internal void SetSummary(RfMeasurement? reading, Func<string, string> localize)
    {
        RfMeasureLabel.Text = localize("RfPeakSpan");
        RfPeakSpan.Text = reading == null ? "—" : reading.B is { } q
            ? $"{reading.A.Max - reading.A.Min} / {q.Max - q.Min}" : $"{reading.A.Max - reading.A.Min}";
    }

    internal void SetDetails(RfMeasurement? m, RfReadoutSource source, Func<string, string> localize, CultureInfo settingsCulture)
    {
        bool iq = m == null ? source.IsIq : m.B != null;
        RfMeasureHeading.Text = localize("RfMeasureHeading");
        RfChannelA.Text = iq ? "I" : "ADC";
        RfChannelB.Text = iq ? "Q" : "";
        void Column(RfLevels? ch, TextBlock min, TextBlock max, TextBlock pp, TextBlock rms, TextBlock clips, string empty)
        {
            min.Text = ch?.Min.ToString(settingsCulture) ?? empty;
            max.Text = ch?.Max.ToString(settingsCulture) ?? empty;
            pp.Text = ch is null ? empty : (ch.Max - ch.Min).ToString(settingsCulture);
            rms.Text = ch?.Rms.ToString("F1", settingsCulture) ?? empty;
            clips.Text = ch?.Clips.ToString("N0", settingsCulture) ?? empty;
        }
        Column(m?.A, RfMinA, RfMaxA, RfPpA, RfRmsA, RfClipsA, "—");
        Column(m?.B, RfMinB, RfMaxB, RfPpB, RfRmsB, RfClipsB, iq ? "—" : "");
        RfReading.Text = string.Format(settingsCulture, localize("RfInputSamples"), m?.Frames.ToString("N0", settingsCulture) ?? "—",
            (source.InputRate / 1e6)?.ToString("G", settingsCulture) ?? "—");
        RfFile.Visibility = string.IsNullOrEmpty(RfFile.Text) ? Visibility.Collapsed : Visibility.Visible;
    }
}
