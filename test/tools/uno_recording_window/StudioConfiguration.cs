using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public static partial class StartupHook
{
    private static async Task CheckStudioSettingsAndReportsAsync(FrameworkElement page)
    {
        Navigate(page, "QcModeButton");
        var report = (UserControl)page.FindName("Reports");
        var check = page.GetType().GetMethod("CheckFileAsync", Members)!;
        var outcomes = new List<object>();
        foreach (var (file, title) in new[] { ("clean.mov", "QcPassed"), ("continuity.ts", "TsCheckWarnings"), ("truncated.dv", "DvCheckFailed") })
        {
            await (Task)check.Invoke(page, [Path.Combine(Evidence, "fixtures", file)])!;
            var entry = report.GetType().GetProperty("DisplayedEntry")!.GetValue(report)!;
            string? Get(string property) => entry.GetType().GetProperty(property)!.GetValue(entry)?.ToString();
            if (Get("FileName") != file || Get("TitleKey") != title) throw new InvalidDataException(file);
            outcomes.Add(new { file, title, severity = Get("Severity"), summary = Get("Summary") });
        }
        var settings = (Button)page.FindName("StudioSettingsButton");
        var flyout = (Flyout)settings.Flyout;
        flyout.ShowAt(settings);
        var panel = (FrameworkElement)flyout.Content;
        var theme = (ComboBox)panel.FindName("ThemeChoice");
        var language = (ComboBox)panel.FindName("LanguageChoice");
        var heading = (TextBlock)report.FindName("QcHeading");
        var labels = new HashSet<string>();
        foreach (ComboBoxItem item in language.Items)
        {
            language.SelectedItem = item;
            if (!labels.Add(heading.Text)) throw new InvalidDataException("Duplicated QC heading for " + item.Tag);
            foreach (ComboBoxItem appearance in theme.Items)
            {
                theme.SelectedItem = appearance;
                var expected = (string)appearance.Tag == "System" ? ElementTheme.Default : Enum.Parse<ElementTheme>((string)appearance.Tag);
                if (page.RequestedTheme != expected) throw new InvalidDataException("Theme " + appearance.Tag);
            }
        }
        language.SelectedIndex = 0;
        theme.SelectedIndex = 0;
        flyout.Hide();
        File.WriteAllText(Path.Combine(Evidence, "configuration.json"), JsonSerializer.Serialize(new { outcomes, labels }));
        Navigate(page, "CaptureModeButton");
    }
}
