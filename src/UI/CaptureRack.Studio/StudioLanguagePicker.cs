using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioLanguagePicker : ComboBox
{
    public StudioLanguagePicker()
    {
        Items.Add(new ComboBoxItem { Tag = "en", Content = "English" });
        Items.Add(new ComboBoxItem { Tag = "zh-Hans", Content = "简体中文" });
        Items.Add(new ComboBoxItem { Tag = "zh-Hant", Content = "繁體中文" });
        Items.Add(new ComboBoxItem { Tag = "ja", Content = "日本語" });
    }
}
