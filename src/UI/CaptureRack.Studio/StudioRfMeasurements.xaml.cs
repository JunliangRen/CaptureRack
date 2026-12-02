using System.Globalization;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfMeasurements : UserControl
{
    public StudioRfMeasurements() => InitializeComponent();

    internal void SetDetails(RfMeasurement? m, bool iq, int? rate, Func<string,string> localize, CultureInfo settingsCulture)
    {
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
            (rate / 1e6)?.ToString("G", settingsCulture) ?? "—");
        RfFile.Visibility = string.IsNullOrEmpty(RfFile.Text) ? Visibility.Collapsed : Visibility.Visible;
    }
}
