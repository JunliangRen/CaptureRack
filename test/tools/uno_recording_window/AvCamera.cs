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
}
