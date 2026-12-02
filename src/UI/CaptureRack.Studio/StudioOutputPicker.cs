using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioOutputPicker : ComboBox
{
    public StudioOutputPicker()
    {
        Items.Add(new ComboBoxItem { Name = "NativeOutputItem", Tag = "Native" });
        Items.Add(new ComboBoxItem { Name = "SoftwareOutputItem", Tag = "Software" });
    }

    internal void ApplyLanguage(Func<string, string> localize)
    {
        ((ComboBoxItem)Items[0]).Content = localize("EncodingNative");
        ((ComboBoxItem)Items[1]).Content = localize("EncodingSoftware");
    }
}
