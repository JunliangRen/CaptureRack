using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioVgaControl : UserControl
{
    public StudioVgaControl()
    {
        InitializeComponent();
        VgaResetButton.Click += (_, _) => Vga.Value = 8;
        Vga.ValueChanged += (_, _) => RefreshValue();
        Vga.IsEnabledChanged += (_, _) => RefreshValue();
        RefreshValue();
    }

    internal Slider Slider => Vga;
    internal void ApplyLanguage(Func<string, string> labels)
    {
        VgaLabel.Text = labels("RtlVgaDefault");
        VgaResetButton.Content = labels("RfVgaReset");
    }
    private void RefreshValue()
    {
        VgaValueText.Text = ((int)Vga.Value).ToString();
        VgaResetButton.IsEnabled = Vga.IsEnabled && Vga.Value != 8;
    }
}
