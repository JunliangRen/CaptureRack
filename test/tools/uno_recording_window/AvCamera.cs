using CaptureRack.Monitoring.Session;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public static partial class StartupHook
{
    private delegate int RequestCount();
    private delegate void FinishRequest();
    private delegate void SetCatalog(int state);

    private static async Task ExerciseAvCameraAsync(FrameworkElement page, string fixture)
    {
        var handle = NativeLibrary.Load(fixture);
        NativeLibrary.SetDllImportResolver(Assembly.Load("CaptureRack.Camera"),
            (name, _, _) => name == "CaptureRackAvCamera" ? handle : IntPtr.Zero);
        var count = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_camera_requests"));
        var set = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_camera_set"));
        await ChooseSourceAsync(page, "AvFoundation");
        var monitor = Part(page, "MonitorContent");
        var card = (FrameworkElement)((ContentPresenter)Part(monitor, "CameraInspector")).Content;
        var busy = Part(card, "BusyBar");
        var title = (TextBlock)Part(card, "NoticeTitle");
        var devices = (ComboBox)Part(card, "DevicePicker");
        var refresh = (Button)Part(card, "RefreshButton");
        async Task CheckNotice(string text)
        {
            await Until(() => busy.Visibility == Visibility.Collapsed && title.Text == text, text);
            if (devices.Items.Count != 0 || Part(card, "FormatPanel").Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Unavailable cameras retained a selectable format.");
        }
        await CheckNotice("Choose Refresh to allow camera access.");
        if (count() != 0) throw new InvalidOperationException("Selecting a camera source requested permission.");
        Press(refresh);
        await CheckNotice("Allow CaptureRack in System Settings › Privacy & Security › Camera, then refresh.");
        set(1);
        Press(refresh);
        await CheckNotice("Camera access is restricted on this Mac.");
        set(3);
        Press(refresh);
        await CheckNotice("No video capture devices found.");
        set(4);
        Press(refresh);
        await Until(() => devices.Items.Count == 2 && busy.Visibility == Visibility.Collapsed, "two same-name cameras");
        string? Value(object? item, string property) => item?.GetType().GetProperty(property)?.GetValue(item) as string;
        var size = (ComboBox)Part(card, "ResolutionPicker");
        var rate = (ComboBox)Part(card, "FrameRatePicker");
        var encoding = (ComboBox)Part(card, "ColorSpacePicker");
        if (Value(rate.SelectedItem, "Label") != "29.97 fps" || Value(encoding.SelectedItem, "Label") != "2vuy")
            throw new InvalidOperationException("The inspector lost the active fractional frame rate or pixel format.");
        devices.SelectedIndex = 1;
        size.SelectedItem = size.Items.Cast<object>().Single(item => Value(item, "Label") == "1280 × 720");
        Press(refresh);
        await Until(() => busy.Visibility == Visibility.Collapsed, "restored selection");
        if (Value(devices.SelectedItem, "Id") != "B" || Value(size.SelectedItem, "Label") != "1280 × 720" ||
            Value(rate.SelectedItem, "Label") != "25 fps" || count() != 1)
            throw new InvalidOperationException("Refresh changed the device, selected format or permission count.");
        await CheckAvRecordingAsync(page, monitor, handle);
        set(3);
        Press(refresh);
        await CheckNotice("No video capture devices found.");
        set(5);
        Press(refresh);
        await CheckNotice("Choose Refresh to allow camera access.");
        Press(refresh);
        await Until(() => count() == 2, "outstanding OS permission request");
        await ChooseSourceAsync(page, "TestSignal");
        Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_camera_finish"))();
        await ChooseSourceAsync(page, "AvFoundation");
        var newCard = (FrameworkElement)((ContentPresenter)Part(monitor, "CameraInspector")).Content;
        await Until(() => ((TextBlock)Part(newCard, "NoticeTitle")).Text.StartsWith("Allow CaptureRack") &&
            Part(newCard, "BusyBar").Visibility == Visibility.Collapsed, "independent inspector after late permission callback");
        if (count() != 2) throw new InvalidOperationException("Reopening the inspector requested access.");
        await ChooseSourceAsync(page, "TestSignal");
        File.WriteAllText(Path.Combine(Evidence, "camera-catalog.json"), JsonSerializer.Serialize(new { requests = count(), cameras = 2 }));
    }

    private static async Task CheckAvRecordingAsync(FrameworkElement page, FrameworkElement monitor, IntPtr handle)
    {
        var input = (ILiveMediaSource)monitor.GetType().GetField("camera", Members)!.GetValue(monitor)!;
        var preview = (Button)Part(monitor, "PreviewButton");
        var record = (Button)Part(monitor, "RecordButton");
        ((TextBox)Part(monitor, "OutputDirectory")).Text = Evidence;
        var drop = Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_camera_drop"));
        var opens = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_camera_sessions"));
        long Displayed() => (long)monitor.GetType().GetField("displayedPictures", Members)!.GetValue(monitor)!;
        var slot = (SemaphoreSlim)page.GetType().GetField("clipQcSlot", Members)!.GetValue(page)!;
        var checks = (System.Collections.IDictionary)page.GetType().GetField("cameraChecks", Members)!.GetValue(page)!;
        var clips = new List<string>();
        Press(preview);
        await Until(() => Displayed() >= 2 && record.IsEnabled, "live AVFoundation preview");
        bool holding = true;
        await slot.WaitAsync();
        try
        {
            for (int clip = 0; clip < 2; ++clip)
            {
                Press(record);
                await Until(() => input.IsRecording, "AVFoundation recording started");
                if (clip == 1)
                {
                    if (checks[clips[0]] is not Task { IsCompleted: false })
                        throw new InvalidDataException("First camera clip missing from background QC.");
                    slot.Release();
                    holding = false;
                }
                long first = Displayed();
                await Until(() => Displayed() >= first + 2, "first recorded pictures");
                if (clip == 0) drop();
                long middle = Displayed();
                await Until(() => Displayed() >= middle + 6, "pictures after simulated driver drop");
                Press(record);
                await Until(() => !input.IsRecording && !input.IsFinalizing && input.SavedPath is { } path &&
                    File.Exists(path) && !clips.Contains(path), "AVFoundation clip finalized");
                clips.Add(input.SavedPath!);
                long stopped = Displayed();
                await Until(() => Displayed() >= stopped + 3 && record.IsEnabled, "preview continues after camera clip");
            }
            Press(preview);
            await Until(() => !input.IsCapturing && preview.IsEnabled, "AVFoundation session closed");
            if (opens() != 1) throw new InvalidDataException("Camera reopened between recordings.");
        }
        finally { if (holding) slot.Release(); }
        await Until(() => checks.Values.Cast<Task>().All(t => t.IsCompleted), "both camera QC jobs finished");
        File.WriteAllText(Path.Combine(Evidence, "clips.json"), JsonSerializer.Serialize(clips));
    }
}
