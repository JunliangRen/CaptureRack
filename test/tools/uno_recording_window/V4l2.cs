using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public static partial class StartupHook
{
    private static async Task ExerciseV4l2Async(FrameworkElement page, string mode)
    {
        if (mode == "fixture")
        {
            var handle = NativeLibrary.Load(Path.Combine(Evidence, "catalog.so"));
            NativeLibrary.SetDllImportResolver(Assembly.Load("CaptureRack.Camera"),
                (name, _, _) => name == "libc" ? handle : IntPtr.Zero);
        }
        var header = Header(page);
        var opener = (Button)header.FindName("QuickSourceButton");
        opener.Flyout.ShowAt(opener);
        var rack = (ItemsControl)header.FindName("SourceRackList");
        Button? Source() => Descendants(rack).OfType<Button>().FirstOrDefault(b => Equals(b.Tag, "linux.v4l2"));
        await Until(() => Source() != null, "open Linux camera source");
        Press(Source()!);
        var card = (FrameworkElement)((ContentPresenter)Part(page, "CameraDiscoveryInspector")).Content;
        var devices = (ComboBox)Part(card, "DevicePicker");
        var busy = Part(card, "BusyBar");
        await Until(() => busy.Visibility == Visibility.Collapsed, "Linux discovery");
        var status = ((TextBlock)Part(card, "NoticeTitle")).Text;
        if (mode == "empty")
        {
            if (devices.Items.Count != 0 || status != "No V4L2 video capture devices found.")
                throw new InvalidOperationException("Empty video device list: " + status);
        }
        else if (mode == "fixture")
        {
            var errors = ((TextBlock)Part(card, "NoticeMessage")).Text;
            if (devices.Items.Count != 1 || !errors.Contains("/dev/video197") || errors.Contains("/dev/video198") || errors.Contains("/dev/video199"))
                throw new InvalidOperationException($"Node filtering and access error: {devices.Items.Count}, {errors}");
            var size = (ComboBox)Part(card, "ResolutionPicker");
            var rate = (ComboBox)Part(card, "FrameRatePicker");
            var color = (ComboBox)Part(card, "ColorSpacePicker");
            string Label(object? item) => item?.GetType().GetProperty("Label")?.GetValue(item)?.ToString() ?? "";
            if (Label(size.SelectedItem) != "720 × 480" || Label(color.SelectedItem) != "YUYV" || Label(rate.SelectedItem) != "29.97 fps")
                throw new InvalidOperationException("Default controls did not match the driver format.");
            size.SelectedItem = size.Items.Cast<object>().Single(o => Label(o) == "1280 × 720");
            if (Label(color.SelectedItem) != "MJPG" || !rate.Items.Cast<object>().Any(r => Label(r) == "24 fps")
                || rate.Items.Cast<object>().Any(r => Label(r) == "29.97 fps"))
                throw new InvalidOperationException("Interval step was lost or mixed across formats.");
            var info = ((TextBlock)Part(card, "ReportedFormatText")).Text;
            if (!info.Contains("1001/30000 s") || !info.Contains("1/120 s") || !info.Contains("16 × 8"))
                throw new InvalidOperationException(info);
            Press((Button)Part(card, "RefreshButton"));
            await Until(() => busy.Visibility == Visibility.Collapsed, "refreshed V4L2 formats");
            if (Label(size.SelectedItem) != "1280 × 720" || Label(color.SelectedItem) != "MJPG")
                throw new InvalidOperationException("Refresh lost a supported selection.");
        }
        var count = devices.Items.Count;
        await ChooseSourceAsync(page, "TestSignal");
        File.WriteAllText(Path.Combine(Evidence, "v4l2-window.json"), JsonSerializer.Serialize(new { mode, count, status }));
    }
}
