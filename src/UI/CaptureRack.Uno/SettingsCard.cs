using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio.Platform;

// Toolkit 8.2 targets an older Uno ABI. Use the native Uno content presenter
// for the same settings row until the Toolkit supports this runtime.
public sealed partial class SettingsCard : ContentControl
{
    public SettingsCard() => Style = (Style)Application.Current.Resources["StudioSettingsCardStyle"];

    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingsCard), new PropertyMetadata(""));
    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingsCard), new PropertyMetadata(""));
    public static readonly DependencyProperty HeaderIconProperty =
        DependencyProperty.Register(nameof(HeaderIcon), typeof(IconElement), typeof(SettingsCard), new PropertyMetadata(null));

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public IconElement HeaderIcon { get => (IconElement)GetValue(HeaderIconProperty); set => SetValue(HeaderIconProperty, value); }
}
