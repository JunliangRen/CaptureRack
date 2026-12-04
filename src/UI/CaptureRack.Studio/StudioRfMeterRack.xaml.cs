using System.Globalization;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfMeterRack : StackPanel
{
    public StudioRfMeterRack() => InitializeComponent();

    public bool IsIq
    {
        get => RfMeterB.Visibility == Visibility.Visible;
        set => RfMeterB.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Show(RfMeasurement reading, bool applyTransforms = true)
    {
        RfMeterA.Show(reading.B is null ? "ADC" : "I", reading.A, reading.FullScale, applyTransforms);
        if (reading.B is { } q)
            RfMeterB.Show("Q", q, reading.FullScale, applyTransforms);
    }

    public void StepBallistics()
    {
        RfMeterA.StepBallistics();
        if (IsIq) RfMeterB.StepBallistics();
    }

    public void Reset()
    {
        RfMeterA.Reset();
        RfMeterB.Reset();
    }

    public void ApplyLanguage(Func<string, string> localize, CultureInfo culture)
    {
        RfMeterA.ApplyLanguage(localize, culture);
        RfMeterB.ApplyLanguage(localize, culture);
    }

    public void RefreshTheme()
    {
        RfMeterA.RefreshTheme();
        RfMeterB.RefreshTheme();
    }
}
