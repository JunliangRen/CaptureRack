using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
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

    internal static async Task CaptureWorkspaceAsync(Window window, FrameworkElement root, string directory, string source, Action<Button> press)
    {
        int width = int.Parse(Environment.GetEnvironmentVariable("CAPTURERACK_CAPTURE_WIDTH") ?? "1280");
        // AppKit bounds the height by the hosted display's usable work area.
        int height = int.Parse(Environment.GetEnvironmentVariable("CAPTURERACK_CAPTURE_HEIGHT") ?? "800");
        root.RequestedTheme = ElementTheme.Dark;
        var original = window.AppWindow.Size;
        double scale = root.XamlRoot!.RasterizationScale;
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(
            original.Width + (int)Math.Round((width - root.ActualWidth) * scale),
            original.Height + (int)Math.Round((height - root.ActualHeight) * scale)));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (Math.Abs(root.ActualWidth - width) > 2 || Math.Abs(root.ActualHeight - height) > 2)
        {
            if (clock.Elapsed.TotalSeconds > 10) throw new InvalidDataException($"Workspace viewport {root.ActualWidth} x {root.ActualHeight}");
            await Task.Delay(30);
        }
        await Task.Delay(300);
        root.UpdateLayout();
        bool overlay = width < 1180;
        if (overlay)
        {
            async Task SetDrawerAsync(bool open)
            {
                if ((FindVisible(root, "InspectorPanel") != null) == open) return;
                var toggle = (Button?)FindVisible(root, "ToggleInspectorButton") ?? throw new InvalidDataException("Inspector toggle missing.");
                press(toggle);
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while ((FindVisible(root, "InspectorPanel") != null) != open)
                {
                    if (elapsed.Elapsed.TotalSeconds > 5) throw new InvalidDataException($"Inspector did not change to open={open}.");
                    await Task.Delay(30);
                    root.UpdateLayout();
                }
            }
            await SetDrawerAsync(false);
            await WriteCaptureBitmapAsync(root, width, height, Path.Combine(directory, source + "-stage.bmp"));
            await SetDrawerAsync(true);
            await Task.Delay(300);
            root.UpdateLayout();
        }
        var names = new[] { "CaptureModeButton", "QcModeButton", "QuickSourceButton", "LayoutScopesBtn",
            "InspectorPanel", "InputHeading", "InspectorScroller", "PinInspectorButton", "CloseInspectorButton" };
        var controls = names.Where(name => !overlay || name != "PinInspectorButton").ToDictionary(name => name, name =>
        {
            var item = FindVisible(root, name) ?? throw new InvalidDataException($"Missing {source} control {name}");
            var xy = item.TransformToVisual(root).TransformPoint(new Point());
            return new[] { xy.X, xy.Y, item.ActualWidth, item.ActualHeight };
        });
        if (source == "test-signal")
        {
            // Read the actual rail brush after the theme change. The control builds the
            // rails in code, so their brushes must be refreshed after attachment.
            if (FindVisible(root, "MeterRailsHost") is not Grid rails ||
                (rails.Children[0] as Grid)?.Children[0] is not Border { Background: Microsoft.UI.Xaml.Media.SolidColorBrush rail })
                throw new InvalidDataException("Missing idle PCM meter rail.");
            var color = rail.Color;
            if (color.A == 0 || Math.Max(color.R, Math.Max(color.G, color.B)) >= 100)
                throw new InvalidDataException($"Idle PCM meter retained a light track on the dark capture page: {color}");
        }
        File.WriteAllText(Path.Combine(directory, source + ".json"), JsonSerializer.Serialize(controls));
        await WriteCaptureBitmapAsync(root, width, height, Path.Combine(directory, source + ".bmp"));
    }

    private static async Task WriteCaptureBitmapAsync(FrameworkElement root, int width, int height, string path)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(root, width, height);
        byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
        if (pixels.Length != bitmap.PixelWidth * bitmap.PixelHeight * 4 || pixels.Length == 0)
            throw new InvalidDataException("Invalid desktop screenshot");
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((ushort)0x4d42);
        writer.Write(54 + pixels.Length);
        writer.Write(0); writer.Write(54); writer.Write(40);
        writer.Write(bitmap.PixelWidth); writer.Write(-bitmap.PixelHeight);
        writer.Write((ushort)1); writer.Write((ushort)32);
        writer.Write(0); writer.Write(pixels.Length);
        writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
        writer.Write(pixels);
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
