using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

internal static class StudioRfScopeChoices
{
    internal static ComboBoxItem Populate(ComboBox selector, Func<string, string> label)
    {
        var head = new ComboBoxItem { Tag = "RfScopeHeadSwitch", Content = label("RfScopeHeadSwitch") };
        selector.Items.Add(new ComboBoxItem { Tag = "RfScopeAdc", Content = label("RfScopeAdc") });
        selector.Items.Add(head);
        foreach (var component in new[] { "Y · IRE", "U", "V" })
            selector.Items.Add(new ComboBoxItem { Content = component });
        selector.Items.Add(new ComboBoxItem { Content = "RF FFT" });
        selector.SelectedIndex = 0;
        return head;
    }

    internal static void ApplyLanguage(ComboBox selector, Func<string, string> label)
    {
        foreach (var item in selector.Items.OfType<ComboBoxItem>())
            if (item.Tag is string key) item.Content = label(key);
    }
}
