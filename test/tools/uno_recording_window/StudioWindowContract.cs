using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

// Both acceptance hosts inspect the rendered control tree through this same fixture.
internal static class StudioWindowContract
{
    internal static FrameworkElement? FindVisible(DependencyObject node, string name)
    {
        if (node is FrameworkElement element)
        {
            if (element.Visibility != Visibility.Visible) return null;
            if (element.Name == name && element.ActualWidth > 0 && element.ActualHeight > 0) return element;
        }
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindVisible(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i), name) is { } child) return child;
        return null;
    }

    internal static void CheckCaptureActions(FrameworkElement root, bool recording)
    {
        root.UpdateLayout();
        var start = FindVisible(root, "StartButton") as Button ?? throw new InvalidDataException("Preview action not arranged");
        var record = FindVisible(root, "RecordButton") as Button ?? throw new InvalidDataException("Recording action not arranged");
        var label = FindVisible(record, "RecordActionLabel") as TextBlock ?? throw new InvalidDataException("Recording label not arranged");
        if (Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(record) != label.Text ||
            string.IsNullOrEmpty(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(start)) ||
            (FindVisible(record, "RecordActionDot") != null) == recording ||
            (FindVisible(record, "RecordActionStopIcon") != null) != recording ||
            FindVisible(record, "RecordActionSpinner") != null)
            throw new InvalidDataException($"Unexpected capture controls during recording={recording}: {label.Text}");
    }

    internal static async Task CheckSettingsAsync(Window window, FrameworkElement panel, string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            await Task.Delay(250);
            panel.UpdateLayout();
            WriteSettings(panel, folder, "settings-window");
            return;
        }
        var original = window.AppWindow.Size;
        double originalWidth = panel.ActualWidth, originalHeight = panel.ActualHeight;
        try
        {
            // Match the usable settings viewport across the native title bar and Uno shell.
            int width = int.Parse(Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_WIDTH") ?? "900");
            int height = int.Parse(Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_HEIGHT") ?? "600");
            double scale = panel.XamlRoot!.RasterizationScale;
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(
                original.Width + (int)Math.Round((width - panel.ActualWidth) * scale),
                original.Height + (int)Math.Round((height - panel.ActualHeight) * scale)));
            var until = System.Diagnostics.Stopwatch.StartNew();
            while (Math.Abs(panel.ActualWidth - width) > 2 || Math.Abs(panel.ActualHeight - height) > 2)
            {
                if (until.Elapsed.TotalSeconds > 8)
                    throw new InvalidDataException($"Settings viewport {panel.ActualWidth} x {panel.ActualHeight}");
                await Task.Delay(30);
            }
            // The ScrollView arranges its children on a later composition tick.
            var settle = System.Diagnostics.Stopwatch.StartNew();
            var row = (ComboBox)FindVisible(panel, "ThemePicker")!;
            while (row.TransformToVisual(panel).TransformPoint(new Point()).X + row.ActualWidth > width)
            {
                if (settle.Elapsed.TotalSeconds > 5) throw new InvalidDataException("Settings row outside the resized viewport");
                await Task.Delay(30);
            }
            await Task.Delay(250);
            panel.UpdateLayout();
            WriteSettings(panel, folder, "settings-matched");
        }
        finally { window.AppWindow.Resize(original); }
        var restore = System.Diagnostics.Stopwatch.StartNew();
        while (Math.Abs(panel.ActualWidth - originalWidth) > 2 || Math.Abs(panel.ActualHeight - originalHeight) > 2)
        {
            if (restore.Elapsed.TotalSeconds > 8) throw new InvalidDataException("Settings viewport failed to restore");
            await Task.Delay(30);
        }
        // Both checkouts now have the same prior viewport and ScrollPresenter layout history.
        await Task.Delay(250);
        panel.UpdateLayout();
        WriteSettings(panel, folder, "settings-window");
    }

    private static void WriteSettings(FrameworkElement panel, string folder, string file)
    {
        var names = new[] { "ThemePicker", "LanguagePicker", "AudioOutputPicker" };
        var rows = names.Select(name =>
        {
            var control = FindVisible(panel, name) as ComboBox ?? throw new InvalidDataException(name);
            var position = control.TransformToVisual(panel).TransformPoint(new Point());
            return new { name, position.X, position.Y, width = control.ActualWidth, height = control.ActualHeight,
                tags = control.Items.OfType<ComboBoxItem>().Select(item => item.Tag?.ToString()).ToArray() };
        }).ToArray();
        var back = (Button)FindVisible(panel, "BackButton")!;
        var focused = FocusManager.GetFocusedElement(panel.XamlRoot!) as FrameworkElement;
        File.WriteAllText(Path.Combine(folder, file + ".json"), JsonSerializer.Serialize(new
        {
            scale = panel.XamlRoot!.RasterizationScale, panel.ActualWidth, panel.ActualHeight,
            backVisible = back.ActualWidth > 0, focused = focused?.Name, rows
        }));
    }
}
