using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public static partial class StartupHook
{
    private static async Task ExerciseDeckLinkAsync(FrameworkElement page, string library)
    {
        var handle = NativeLibrary.Load(library);
        NativeLibrary.SetDllImportResolver(Assembly.Load("CaptureRack.DeckLink"),
            (name, _, _) => name == "CaptureRackDeckLink" ? handle : IntPtr.Zero);
        var sessions = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_sessions"));
        var route = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_route"));
        var signal = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_signal"));
        await ChooseSourceAsync(page, "DeckLink");
        var monitor = Part(page, "MonitorContent");
        var inspector = (ContentPresenter)Part(monitor, "CameraInspector");
        await Until(() => monitor.Visibility == Visibility.Visible && inspector.Content is FrameworkElement, "DeckLink workspace");
        var card = (FrameworkElement)inspector.Content;
        var devices = (ComboBox)Part(card, "DevicePicker");
        var video = (ComboBox)Part(card, "VideoInputPicker");
        video.SelectedIndex = 1;
        var commands = Part(monitor, "CaptureCommands");
        var preview = (Button)Part(commands, "StartButton");
        var record = (Button)Part(commands, "RecordButton");
        ((TextBox)Part(monitor, "OutputDirectory")).Text = Evidence;
        var input = (ILiveMediaSource)monitor.GetType().GetField("camera", Members)!.GetValue(monitor)!;
        long Displayed() => (long)monitor.GetType().GetField("displayedPictures", Members)!.GetValue(monitor)!;
        Press(preview);
        await Until(() => input.PreviewFailure != null ? throw new InvalidOperationException(input.PreviewFailure) :
            Displayed() >= 3 && record.IsEnabled && input.AudioInfo?.Channels == 2, "received DeckLink picture and PCM");
        if (devices.IsEnabled || route() != 2) throw new InvalidDataException("Active DeckLink routing was not applied and locked.");
        await CheckCameraFullscreenAsync(monitor, Displayed);
        signal(0);
        await Until(() => !input.HasInput && input.ReceivedUnits > input.DecodedFrames, "DeckLink signal loss");
        signal(1);
        await Until(() => input.HasInput && record.IsEnabled, "DeckLink signal recovery");
        var slot = (SemaphoreSlim)page.GetType().GetField("clipQcSlot", Members)!.GetValue(page)!;
        var checks = (System.Collections.IDictionary)page.GetType().GetField("cameraChecks", Members)!.GetValue(page)!;
        var clips = new List<string>();
        var outputCard = Part(monitor, "OutputCard");
        var outputPicker = (ComboBox)Part(outputCard, "RecordingOutputPicker");
        await slot.WaitAsync();
        bool held = true;
        try
        {
            for (int i = 0; i < 2; i++)
            {
                if (i == 1)
                {
                    outputPicker.SelectedIndex = 1;
                    var codecs = (ComboBox)Part(outputCard, "VideoCodecPicker");
                    codecs.SelectedItem = codecs.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Ffv1"));
                    ((ComboBox)Part(outputCard, "AudioCodecPicker")).SelectedIndex = 0;
                }
                Press(record);
                await Until(() => input.IsRecording, "DeckLink recording attached");
                if (i == 1)
                {
                    if (checks[clips[0]] is not Task { IsCompleted: false }) throw new InvalidDataException("Previous DeckLink QC was not queued.");
                    slot.Release();
                    held = false;
                }
                long started = Displayed();
                await Until(() => Displayed() >= started + 8, "DeckLink pictures while recording");
                Press(record);
                await Until(() => !input.IsRecording && !input.IsFinalizing && input.SavedPath is { } path &&
                    !clips.Contains(path) && File.Exists(path), "published DeckLink clip");
                clips.Add(input.SavedPath!);
                long stopped = Displayed();
                await Until(() => Displayed() >= stopped + 3 && record.IsEnabled, "continued DeckLink preview");
            }
        }
        finally { if (held) slot.Release(); }
        Press(preview);
        await Until(() => !input.IsCapturing && devices.IsEnabled, "DeckLink closed");
        if (sessions() != 1 || route() != 1) throw new InvalidDataException("Session count or restored DeckLink route is incorrect.");
        outputPicker.SelectedIndex = 0;
        // Auto detection must finish the old clip before switching the running SDK stream.
        var modes = (ComboBox)Part(card, "ModePicker");
        modes.SelectedIndex = 0;
        Press(preview);
        await Until(() => input.CanRecord && record.IsEnabled, "automatic DeckLink mode");
        async Task StartClip()
        {
            Press(record);
            await Until(() => input.IsRecording, "attached DeckLink fault-check clip");
            long first = Displayed();
            await Until(() => Displayed() >= first + 5, "accepted DeckLink fault-check prefix");
        }
        await StartClip();
        Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_change_mode"))();
        await Until(() => !input.IsRecording && sessions() == 3 && record.IsEnabled && input.SavedPath != null,
            "published original mode and followed detected input");
        var switched = input.SavedPath!;
        await StartClip();
        await input.StopForCloseAsync();
        if (input.IsCapturing || !File.Exists(input.SavedPath) || input.SavedPath == switched)
            throw new InvalidDataException("Closing with an active DeckLink clip did not publish it.");
        var closed = input.SavedPath!;
        await Until(() => preview.IsEnabled, "released DeckLink after active close");
        Press(preview);
        await Until(() => input.CanRecord && record.IsEnabled, "DeckLink reopened");
        await StartClip();
        Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_fail_read"))();
        await Until(() => !input.IsCapturing && input.PreviewFailure != null && File.Exists(input.SavedPath),
            "preserved media and error after a failed SDK read");
        if (route() != 1) throw new InvalidDataException("DeckLink route was not restored after failure.");
        File.WriteAllText(Path.Combine(Evidence, "decklink-stops.json"), JsonSerializer.Serialize(new { switched, closed, failed = input.SavedPath }));
        await Until(() => checks.Values.Cast<Task>().All(t => t.IsCompleted), "completed DeckLink reports");
        await ChooseSourceAsync(page, "TestSignal");
        File.WriteAllText(Path.Combine(Evidence, "decklink-window.json"), JsonSerializer.Serialize(clips));
    }
}
