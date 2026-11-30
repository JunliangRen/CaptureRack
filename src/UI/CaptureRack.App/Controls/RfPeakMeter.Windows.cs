using Microsoft.UI.Xaml;

namespace CaptureRack.App.Controls;

public sealed partial class RfPeakMeter
{
    partial void Pulse(UIElement indicator) => StudioFeedback.PulseElement(indicator);
}
