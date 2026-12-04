using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public static partial class StartupHook
{
    private static async Task CheckStudioSettingsAndReportsAsync(Window window, FrameworkElement page)
    {
        Navigate(page, "QcModeButton");
        var report = (UserControl)page.FindName("Reports");
        var check = page.GetType().GetMethod("CheckFileAsync", Members)!;
        var outcomes = new List<object>();
        foreach (var (file, title) in new[] { ("clean.mov", "QcPassed"), ("continuity.ts", "TsCheckWarnings"), ("truncated.dv", "DvCheckFailed") })
        {
            var path = Path.Combine(Evidence, "fixtures", file);
            var displayed = report.GetType().GetProperty("DisplayedEntry")!;
            var previous = displayed.GetValue(report);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reserved = RecordingQc(page).EnqueueOnWorker(path, () => release.Task);
            try
            {
                await (Task)check.Invoke(page, [path])!;
                var status = (InfoBar)page.FindName("Status");
                if (!ReferenceEquals(displayed.GetValue(report), previous) || !status.IsOpen || status.Title != "Recorded clip")
                    throw new InvalidDataException($"Opening {file} while its recording QC was pending ran another check.");
            }
            finally
            {
                release.TrySetResult();
                await reserved;
            }
            await (Task)check.Invoke(page, [path])!;
            var entry = displayed.GetValue(report)!;
            string? Get(string property) => entry.GetType().GetProperty(property)!.GetValue(entry)?.ToString();
            if (Get("FileName") != file || Get("TitleKey") != title) throw new InvalidDataException(file);
            var banner = (Border)Part(report, "QcOutcomeBanner");
            var titleText = ((TextBlock)Part(report, "QcOutcome")).Text;
            var warnings = (IReadOnlyList<string>)entry.GetType().GetProperty("Warnings")!.GetValue(entry)!;
            string? resultLabel = null;
            foreach (var workspace in new[] { "MonitorContent", "RfContent" })
            {
                var footer = Part(Part(page, workspace), "Footer");
                var badge = (Button)Part(footer, "QcResultsButton");
                var dot = (Microsoft.UI.Xaml.Shapes.Rectangle)Part(footer, "QcResultsDot");
                var label = ((TextBlock)Part(footer, "QcResultsLabel")).Text;
                static Windows.UI.Color Color(Microsoft.UI.Xaml.Media.Brush brush) =>
                    ((Microsoft.UI.Xaml.Media.SolidColorBrush)brush).Color;
                if (Color(dot.Fill) != Color(banner.BorderBrush) || Color(badge.BorderBrush) != Color(banner.BorderBrush)
                    || Color(badge.Background) != Color(banner.Background) || string.IsNullOrWhiteSpace(label)
                    || (warnings.Count == 0 && label != titleText) || (resultLabel != null && resultLabel != label))
                    throw new InvalidDataException($"{workspace} QC result for {file}: {label}");
                resultLabel = label;
            }
            outcomes.Add(new { file, title, severity = Get("Severity"), summary = Get("Summary"), resultLabel });
        }
        var settings = (Button)Header(page).FindName("OpenSettingsButton");
        Press(settings);
        var panel = (UserControl)page.FindName("SettingsPage");
        if (panel.Visibility != Visibility.Visible) throw new InvalidOperationException("Settings did not open.");
        await Until(() => StudioWindowContract.FindVisible(panel, "LanguagePicker") != null, "render shared settings controls");
        var theme = (ComboBox)StudioWindowContract.FindVisible(panel, "ThemePicker")!;
        var language = (ComboBox)StudioWindowContract.FindVisible(panel, "LanguagePicker")!;
        await StudioWindowContract.CheckSettingsAsync(window, panel, Evidence);
        var heading = (TextBlock)report.FindName("QcHeading");
        // The selected DV report remains in history while a new MOV is being decoded.
        // Switching the UI language must leave the foreground file and its progress visible.
        var pending = (Task)check.Invoke(page, [Path.Combine(Evidence, "fixtures", "clean.mov")])!;
        if (pending.IsCompleted) throw new InvalidOperationException("Expected an active MOV check");
        language.SelectedIndex = 1;
        if (((TextBlock)report.FindName("QcFileName")).Text != "clean.mov" ||
            ((ProgressBar)report.FindName("QcProgressBar")).Visibility != Visibility.Visible)
            throw new InvalidDataException("Changing language replaced the active QC presentation");
        await pending;
        var labels = new HashSet<string>();
        var deviceLabels = new HashSet<string>();
        var outputs = (ComboBox)StudioWindowContract.FindVisible(panel, "AudioOutputPicker")!;
        foreach (ComboBoxItem item in language.Items)
        {
            language.SelectedItem = item;
            if (!labels.Add(heading.Text)) throw new InvalidDataException("Duplicated QC heading for " + item.Tag);
            var systemDefault = (CaptureRack.Audio.PlaybackDevice)outputs.Items[0];
            if (systemDefault.Id != "" || !deviceLabels.Add(systemDefault.Name))
                throw new InvalidDataException("Stale default output label for " + item.Tag);
            foreach (ComboBoxItem appearance in theme.Items)
            {
                theme.SelectedItem = appearance;
                var expected = (string)appearance.Tag == "System" ? ElementTheme.Default : Enum.Parse<ElementTheme>((string)appearance.Tag);
                if (page.RequestedTheme != expected) throw new InvalidDataException("Theme " + appearance.Tag);
            }
        }
        language.SelectedIndex = 0;
        theme.SelectedIndex = 0;
        Press((Button)StudioWindowContract.FindVisible(panel, "BackButton")!);
        if (panel.Visibility != Visibility.Collapsed || report.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Settings did not return to QC.");
        File.WriteAllText(Path.Combine(Evidence, "configuration.json"), JsonSerializer.Serialize(new { outcomes, labels }));
        Navigate(page, "CaptureModeButton");
    }
}
