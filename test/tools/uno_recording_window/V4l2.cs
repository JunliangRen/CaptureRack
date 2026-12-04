using CaptureRack.Monitoring.Session;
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
        var monitor = (FrameworkElement)Part(page, "MonitorContent");
        var card = (FrameworkElement)((ContentPresenter)Part(monitor, "CameraInspector")).Content;
        var input = monitor.GetType().GetField("camera", Members)!.GetValue(monitor)!;
        if (mode != "real") input.GetType().GetMethod("Refresh", Members)!.Invoke(input, [Path.Combine(Evidence, "dev")]);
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
            var source = (ILiveMediaSource)input;
            var preview = (Button)Part(monitor, "PreviewButton");
            var record = (Button)Part(monitor, "RecordButton");
            ((TextBox)Part(monitor, "OutputDirectory")).Text = Evidence;
            var clips = new List<string>();
            var slot = (SemaphoreSlim)page.GetType().GetField("clipQcSlot", Members)!.GetValue(page)!;
            bool holdQc = true;
            await slot.WaitAsync();
            try
            {
                long Displayed() => (long)monitor.GetType().GetField("displayedPictures", Members)!.GetValue(monitor)!;
                foreach (var resolution in new[] { "1280 × 720", "720 × 480" })
                {
                    size.SelectedItem = size.Items.Cast<object>().Single(o => Label(o) == resolution);
                    if (resolution == "720 × 480")
                    {
                        rate.SelectedItem = rate.Items.Cast<object>().Single(o => Label(o) == "29.97 fps");
                        if (Label(color.SelectedItem) != "YUYV") throw new InvalidDataException("YUYV selection was lost.");
                    }
                    Press(preview);
                    await Until(() => source.DecodedFrames >= 3 && Displayed() >= 2 && record.IsEnabled,
                        "live V4L2 picture and recording readiness: " + resolution);
                    for (int i = 0; i < 2; i++)
                    {
                        Press(record);
                        await Until(() => source.IsRecording, "V4L2 clip start");
                        if (i == 1 && holdQc)
                        {
                            var checks = (System.Collections.IDictionary)page.GetType().GetField("cameraChecks", Members)!.GetValue(page)!;
                            if (checks[clips[0]] is not Task { IsCompleted: false })
                                throw new InvalidOperationException("The first clip was not queued for independent QC.");
                            holdQc = false;
                            slot.Release();
                        }
                        var first = Displayed();
                        await Until(() => Displayed() >= first + 6, "V4L2 picture during clip");
                        Press(record);
                        await Until(() => !source.IsFinalizing && !source.IsRecording &&
                            source.SavedPath is { } saved && File.Exists(saved) && !clips.Contains(saved), "V4L2 clip publication");
                        clips.Add(source.SavedPath!);
                        var held = Displayed();
                        await Until(() => Displayed() >= held + 3 && record.IsEnabled, "V4L2 preview after stop");
                    }
                    Press(preview);
                    await Until(() => !source.IsCapturing && preview.IsEnabled, "release V4L2 stream");
                }
            }
            finally { if (holdQc) slot.Release(); }
            var pending = (System.Collections.IDictionary)page.GetType().GetField("cameraChecks", Members)!.GetValue(page)!;
            await Until(() => pending.Values.Cast<Task>().All(t => t.IsCompleted), "all camera clip checks completed");
            File.WriteAllText(Path.Combine(Evidence, "clips.json"), JsonSerializer.Serialize(clips));
            var outputCard = Part(monitor, "OutputCard");
            ((ComboBox)Part(outputCard, "RecordingOutputPicker")).SelectedIndex = 1;
            var codecs = (ComboBox)Part(outputCard, "VideoCodecPicker");
            codecs.SelectedItem = codecs.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Ffv1"));
            if (Part(outputCard, "AudioCodecPanel").Visibility == Visibility.Visible)
                throw new InvalidDataException("A video-only camera offered an audio encoder.");
            Press(preview);
            await Until(() => source.DecodedFrames >= 3 && record.IsEnabled, "reopened V4L2 camera");
            Press(record);
            await Until(() => source.IsRecording, "FFV1 clip start");
            var began = source.DecodedFrames;
            await Until(() => source.DecodedFrames >= began + 12 && source.IsRecording, "FFV1 clip before window close");
            File.WriteAllText(Path.Combine(Evidence, "v4l2-window.json"), JsonSerializer.Serialize(new { mode, count = devices.Items.Count, status }));
            using var close = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdotool")
            {
                ArgumentList = { "search", "--onlyvisible", "--name", "^CaptureRack QC$", "windowactivate", "--sync", "key", "alt+F4" },
                UseShellExecute = false
            })!;
            await close.WaitForExitAsync();
            if (close.ExitCode != 0) throw new IOException("The window manager did not accept the close request.");
            // Process exit must come from the operator's window-close path. A hook-driven Close would mask failures.
            await Task.Delay(TimeSpan.FromSeconds(40));
            throw new TimeoutException("The application did not exit after closing an active camera recording.");
        }
        var count = devices.Items.Count;
        await ChooseSourceAsync(page, "TestSignal");
        File.WriteAllText(Path.Combine(Evidence, "v4l2-window.json"), JsonSerializer.Serialize(new { mode, count, status }));
    }
}
