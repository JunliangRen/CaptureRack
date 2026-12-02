using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioThemePicker : ComboBox
{
    public StudioThemePicker()
    {
        Items.Add(new ComboBoxItem { Tag = "Dark", Content = "Dark Studio" });
        Items.Add(new ComboBoxItem { Tag = "System", Content = "Use system setting" });
        Items.Add(new ComboBoxItem { Tag = "Light", Content = "Light Studio" });
    }
}
