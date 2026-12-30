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

    private static IntPtr avCameraFixture;
    private static void InstallAvCameraFixture(string fixture)
    {
        var handle = avCameraFixture = NativeLibrary.Load(fixture);
        NativeLibrary.SetDllImportResolver(Assembly.Load("CaptureRack.Camera"),
            (name, _, _) => name == "CaptureRackAvCamera" ? handle : IntPtr.Zero);
        if (Environment.GetEnvironmentVariable("CAPTURERACK_CAMERA_RESTORE") == "1")
        {
            Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_camera_set"))(4);
            Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_audio_set"))(3);
        }
    }

    private static async Task ExerciseAvCameraAsync(FrameworkElement page)
    {
        var handle = avCameraFixture;
        var count = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_camera_requests"));
        var set = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_camera_set"));
        bool restore = Environment.GetEnvironmentVariable("CAPTURERACK_CAMERA_RESTORE") == "1";
        if (!restore) await ChooseSourceAsync(page, "AvFoundation");
        var monitor = Part(page, "MonitorContent");
        var card = (FrameworkElement)((ContentPresenter)Part(monitor, "CameraInspector")).Content;
        var busy = Part(card, "BusyBar");
        var title = (TextBlock)Part(card, "NoticeTitle");
        var devices = (ComboBox)Part(card, "DevicePicker");
        var refresh = (Button)Part(card, "RefreshButton");
        if (restore)
        {
            await Until(() => devices.Items.Count == 2 && busy.Visibility == Visibility.Collapsed, "discovery after restarting");
            if (devices.SelectedIndex != 1 || count() != 0) throw new InvalidDataException("Unexpected restored device or permission prompt.");
            var audioPicker = (ComboBox)Part(card, "AudioSourcePicker");
            var micAccess = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_audio_set"));
            micAccess(1);
            Press(refresh);
            await Until(() => audioPicker.SelectedIndex == 0 && busy.Visibility == Visibility.Collapsed, "saved microphone unavailable");
            micAccess(3);
            Press(refresh);
            await Until(() => audioPicker.SelectedIndex == 1 && busy.Visibility == Visibility.Collapsed, "saved microphone returns on the same camera");
            set(6);
            Press(refresh);
            await Until(() => devices.Items.Count == 1 && busy.Visibility == Visibility.Collapsed, "preferred camera missing");
            if (audioPicker.SelectedIndex != 0) throw new InvalidDataException("A fallback camera borrowed the preferred microphone.");
            set(7);
            Press(refresh);
            await Until(() => devices.Items.Count == 2 && devices.SelectedIndex == 0 && audioPicker.SelectedIndex == 1 &&
                busy.Visibility == Visibility.Collapsed, "preferred camera returned in a different position");
            set(4);
            Press(refresh);
            await Until(() => devices.SelectedIndex == 1 && busy.Visibility == Visibility.Collapsed, "camera selection with original ordering");
            await CheckRestoredCameraAsync(monitor, card, "1280 × 720", "25 fps", "2vuy", "mic-B");
            return;
        }
        async Task CheckNotice(string text, string glyph = "\uE946")
        {
            await Until(() => busy.Visibility == Visibility.Collapsed && title.Text == text, text);
            if (((FontIcon)Part(card, "NoticeIcon")).Glyph != glyph || devices.Items.Count != 0 || devices.IsEnabled || !refresh.IsEnabled || Part(card, "FormatPanel").Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Unavailable cameras retained a selectable format.");
        }
        await CheckNotice("Choose Refresh to allow camera access.");
        if (count() != 0) throw new InvalidOperationException("Selecting a camera source requested permission.");
        Press(refresh);
        await CheckNotice("Allow CaptureRack in System Settings › Privacy & Security › Camera, then refresh.", "\uE7BA");
        set(1);
        Press(refresh);
        await CheckNotice("Camera access is restricted on this Mac.", "\uE7BA");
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
        var audioRequests = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_audio_requests"));
        var setMic = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_audio_set"));
        var access = (Button)Part(card, "MicrophoneAccess");
        if (audioRequests() != 0 || access.Visibility != Visibility.Visible)
            throw new InvalidDataException("Camera discovery requested microphone access or hid its permission control.");
        var details = Part(card, "FormatDetails");
        Press((Button)Part(details, "DetailsToggleButton"));
        var source = (ILiveMediaSource)monitor.GetType().GetField("camera", Members)!.GetValue(monitor)!;
        encoding.SelectedItem = encoding.Items.Cast<object>().Single(item => Value(item, "Label") == "ZZZZ");
        await CheckPacketInspectionAsync(card, source, "1280 × 720", "ZZZZ", opaque: true);
        encoding.SelectedItem = encoding.Items.Cast<object>().Single(item => Value(item, "Label") == "mp2v");
        await CheckRecordOnlyCameraAsync(page, monitor, card, source, "1280 × 720");
        encoding.SelectedItem = encoding.Items.Cast<object>().Single(item => Value(item, "Label") == "2vuy");
        await CheckIdleCameraDetailsAsync(details, "1280 × 720");
        set(3);
        try { await CheckControlReadFailureAsync(details); }
        finally { set(4); }
        await CheckAvRecordingAsync(page, monitor, handle, false);
        var preview = (Button)Part(monitor, "PreviewButton");
        encoding.SelectedItem = encoding.Items.Cast<object>().Single(item => Value(item, "Label") == "v210");
        await CheckAvV210Async(page, monitor, source, preview);
        encoding.SelectedItem = encoding.Items.Cast<object>().Single(item => Value(item, "Label") == "jpeg");
        await StartWithUnreadableCameraFramesAsync(monitor, source, preview, handle);
        await StopCameraDuringReportAsync(source, card, closing: false);
        await Until(() => !source.IsCapturing && preview.IsEnabled, "release the recovered JPEG stream");
        await CheckStoppedCameraReportAsync(details, unreadable: true, audio: false);
        encoding.SelectedItem = encoding.Items.Cast<object>().Single(item => Value(item, "Label") == "2vuy");
        Press(access);
        await Until(() => busy.Visibility == Visibility.Collapsed && Part(card, "MicrophoneNotice").Visibility == Visibility.Visible,
            "microphone denied independently of camera permission");
        setMic(1);
        Press(refresh);
        await Until(() => busy.Visibility == Visibility.Collapsed && ((TextBlock)Part(card, "MicrophoneNotice")).Text.Contains("restricted"),
            "restricted microphone");
        setMic(3);
        Press(refresh);
        var audio = (ComboBox)Part(card, "AudioSourcePicker");
        await Until(() => busy.Visibility == Visibility.Collapsed && audio.Items.Count == 2, "available microphone after refresh");
        if (audio.SelectedIndex != 0 || audioRequests() != 1) throw new InvalidDataException("Unexpected automatic microphone selection.");
        audio.SelectedIndex = 1;
        await CheckPcmInspectionAsync(details, sample: false, expectAudio: true);
        var pausePcm = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_audio_pause"));
        pausePcm(1);
        try { await CheckPcmInspectionAsync(details, sample: true, expectAudio: false); }
        finally { pausePcm(0); }
        await CheckPcmInspectionAsync(details, sample: true, expectAudio: true);
        await CheckAvRecordingAsync(page, monitor, handle, true);
        audio.SelectedIndex = 0;
        await CheckChangedCameraAudioAsync(details, null);
        audio.SelectedIndex = 1;
        await CheckChangedCameraAudioAsync(details, Value(audio.SelectedItem, "Label"));
        set(3);
        Press(refresh);
        await CheckNotice("No video capture devices found.");
        set(5);
        Press(refresh);
        await Until(() => count() == 2 && busy.Visibility == Visibility.Visible, "outstanding OS permission request");
        if (devices.IsEnabled || refresh.IsEnabled || access.IsEnabled)
            throw new InvalidDataException("Source edits remained available during a permission request.");
        await ChooseSourceAsync(page, "TestSignal");
        Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_camera_finish"))();
        await ChooseSourceAsync(page, "AvFoundation");
        var newCard = (FrameworkElement)((ContentPresenter)Part(monitor, "CameraInspector")).Content;
        await Until(() => ((TextBlock)Part(newCard, "NoticeTitle")).Text.StartsWith("Allow CaptureRack") &&
            Part(newCard, "BusyBar").Visibility == Visibility.Collapsed, "independent inspector after late permission callback");
        if (count() != 2) throw new InvalidOperationException("Reopening the inspector requested access.");
        File.WriteAllText(Path.Combine(Evidence, "camera-catalog.json"), JsonSerializer.Serialize(new { requests = count(), cameras = 2 }));
    }

    private static async Task CheckAvV210Async(FrameworkElement page, FrameworkElement monitor, ILiveMediaSource source, Button preview)
    {
        var commands = (FrameworkElement)monitor.GetType().GetProperty("CaptureCommands", Members)!.GetValue(monitor)!;
        var record = (Button)commands.FindName("RecordButton");
        var output = Part(monitor, "OutputCard");
        var profile = (ComboBox)Part(output, "RecordingOutputPicker");
        var codecs = (ComboBox)Part(output, "VideoCodecPicker");
        var clips = new List<string>();
        long Displayed() => (long)monitor.GetType().GetField("displayedPictures", Members)!.GetValue(monitor)!;
        Press(preview);
        await Until(() => source.IsCapturing && record.IsEnabled, "v210 stream opened");
        long before = Displayed();
        await Until(() => Displayed() >= before + 3, "v210 preview");
        string folder = await CheckCameraFolderAsync(monitor, source, record);
        for (int i = 0; i < 2; ++i)
        {
            profile.SelectedIndex = i;
            if (i == 1) codecs.SelectedItem = codecs.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Ffv1"));
            var previewName = ((TextBlock)Part(output, "RecordingFilenamePreview")).Text;
            Press(record);
            await Until(() => source.IsRecording, "v210 recording");
            long first = Displayed();
            await Until(() => Displayed() >= first + 8, "v210 pictures during recording");
            Press(record);
            await Until(() => record.IsEnabled && !source.IsFinalizing && !source.IsRecording &&
                source.SavedPath is { } path && File.Exists(path) && !clips.Contains(path), "v210 clip publication");
            ClipFilenameCheck.Verify(previewName, source.SavedPath!);
            var inspector = (FrameworkElement)((ContentPresenter)Part(monitor, "CameraInspector")).Content;
            if (Path.GetDirectoryName(source.SavedPath) != folder)
                throw new InvalidDataException("The camera published outside the selected directory.");
            await CheckCameraReportButtonAsync(inspector, source.RecordingReportPath!);
            clips.Add(source.SavedPath!);
        }
        long held = Displayed();
        await Until(() => Displayed() >= held + 2, "v210 preview after recording");
        Press(preview);
        await Until(() => !source.IsCapturing && preview.IsEnabled, "v210 camera released");
        profile.SelectedIndex = 0;
        ((TextBox)Part(monitor, "OutputDirectory")).Text = Evidence;
        await Until(() => RecordingQc(page).Completion.IsCompleted, "v210 background QC");
        File.WriteAllText(Path.Combine(Evidence, "v210-clips.json"), JsonSerializer.Serialize(clips));
    }

    private static async Task CheckAvRecordingAsync(FrameworkElement page, FrameworkElement monitor, IntPtr handle, bool withAudio)
    {
        var input = (ILiveMediaSource)monitor.GetType().GetField("camera", Members)!.GetValue(monitor)!;
        var commands = (FrameworkElement)monitor.GetType().GetProperty("CaptureCommands", Members)!.GetValue(monitor)!;
        var preview = (Button)commands.FindName("StartButton");
        var record = (Button)commands.FindName("RecordButton");
        ((TextBox)Part(monitor, "OutputDirectory")).Text = Evidence;
        var drop = Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_camera_drop"));
        var opens = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_camera_sessions"));
        long Displayed() => (long)monitor.GetType().GetField("displayedPictures", Members)!.GetValue(monitor)!;
        var checks = RecordingQc(page);
        var clips = new List<string>();
        int before = opens();
        var filter = (ComboBox)Part(Part(monitor, "Options"), "PreviewDeinterlacePicker");
        var settingsFilter = (ComboBox)Part(Part(page, "SettingsPage"), "SettingsDeinterlacePicker");
        filter.SelectedIndex = 1;
        StudioWindowContract.CheckDeinterlace(filter, settingsFilter, false, "BobWeave2x");
        Press(preview);
        await Until(() => Displayed() >= 2 && record.IsEnabled && (!withAudio || input.AudioInfo?.Channels == 2), "live AVFoundation preview");
        StudioWindowContract.CheckDeinterlace(filter, settingsFilter, true, "BobWeave2x");
        StudioWindowContract.CheckPlaceholder(Part(monitor, "IdlePreview"), false, false);
        var card = (FrameworkElement)((ContentPresenter)Part(monitor, "CameraInspector")).Content;
        var properties = Part(card, "CameraSettings");
        var apply = (Button)Part(properties, "ApplyCameraControlButton");
        if (!withAudio)
        {
            var mode = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_focus_mode"));
            Press((Button)Part(properties, "CameraControlsToggleButton"));
            var choices = (ComboBox)Part(properties, "CameraControlChoices");
            await Until(() => choices.Items.Count == 2 && apply.IsEnabled, "AVFoundation camera properties");
            if (choices.SelectedIndex != 1 || Part(properties, "ResetCameraControlButton").Visibility == Visibility.Visible)
                throw new InvalidDataException("AVFoundation modes or unknown default changed.");
            choices.SelectedIndex = 0;
            Press(apply);
            await Until(() => apply.IsEnabled && mode() == 0 && choices.SelectedIndex == 0, "lock current focus");
            choices.SelectedIndex = 1;
            Press(apply);
            await Until(() => apply.IsEnabled && mode() == 2, "continuous autofocus");
            await CheckLiveCameraDetailsAsync(Part(card, "FormatDetails"), firstComplete: true);
            await CheckCameraFullscreenAsync(monitor, Displayed);
        }
        FrameworkElement? externalCommands = null;
        if (withAudio)
        {
            ChooseLayout(monitor, "Spectrum");
            var body = Part(Part(monitor, "InstrumentDeck"), "SpectrumBody");
            var trace = (Microsoft.UI.Xaml.Shapes.Polyline)Part(body, "SpectrumTrace");
            object? LatestSpectrum() => monitor.GetType().GetField("displayedSpectrum", Members)!.GetValue(monitor);
            await Until(() => trace.Points.Count > 0, "microphone PCM trace");
            var pause = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_audio_pause"));
            pause(1);
            try
            {
                var start = Displayed();
                await Until(() => Displayed() >= start + 12, "video advances while PCM delivery pauses");
                var held = LatestSpectrum();
                if (held == null || trace.Points.Count == 0) throw new InvalidDataException("Microphone gap erased the spectrum.");
                var points = trace.Points.ToArray();
                var next = Displayed();
                await Until(() => Displayed() >= next + 6, "continued camera preview without PCM");
                if (!ReferenceEquals(held, LatestSpectrum()) || !trace.Points.SequenceEqual(points))
                    throw new InvalidDataException("Retained microphone spectrum changed during the gap.");
                pause(0);
                await Until(() => LatestSpectrum() != null && !ReferenceEquals(held, LatestSpectrum()), "microphone spectrum resumed");
            }
            finally { pause(0); }

            // The hosted Mac has one physical display. Exercise the real second AppKit window and
            // both transports on it. The X11 runner independently checks multi-monitor placement.
            var monitors = page.GetType().Assembly.GetType("CaptureRack.Uno.DesktopScreenBounds")!;
            var screens = (IReadOnlyList<Windows.Graphics.RectInt32>)monitors.GetMethod("Read", Members | BindingFlags.Static)!.Invoke(null, null)!;
            var host = page.GetType().GetField("displays", Members)!.GetValue(page)!;
            host.GetType().GetMethod("ShowExternal", Members)!.Invoke(host, new object[] { screens[0] });
            var window = (Window)monitor.GetType().GetField("externalPreview", Members)!.GetValue(monitor)!;
            var root = (FrameworkElement)window.Content;
            var picture = (Image)Part(Part(root, "PictureLayers"), "PreviewImage");
            await Until(() => root.IsLoaded && picture.Source != null && !ReferenceEquals(root.XamlRoot, page.XamlRoot) &&
                Part(monitor, "Toolbar").Visibility == Visibility.Visible, "secondary AppKit picture and studio controls");
            externalCommands = Part(Part(root, "MiniBar"), "Commands");
        }
        var release = HoldQc(checks);
        try
        {
            for (int clip = 0; clip < 2; ++clip)
            {
                Press(clip == 0 && externalCommands != null ? (Button)Part(externalCommands, "RecordButton") : record);
                await Until(() => input.IsRecording, "AVFoundation recording started");
                if (clip == 0 && withAudio)
                {
                    await CheckCameraListeningAsync(monitor);
                    if (!input.IsRecording) throw new InvalidDataException("Changing the speaker ended the camera clip.");
                }
                if (apply.IsEnabled) throw new InvalidDataException("Camera properties editable during recording.");
                if (clip == 1)
                {
                    if (!await checks.UsesReportPathsAsync(clips[0]))
                        throw new InvalidDataException("First camera clip missing from background QC.");
                    release.TrySetResult();
                }
                long first = Displayed();
                await Until(() => Displayed() >= first + 2, "first recorded pictures");
                if (clip == 0) drop();
                long middle = Displayed();
                await Until(() => Displayed() >= middle + 6, "pictures after simulated driver drop");
                Press(clip == 1 && externalCommands != null ? (Button)Part(externalCommands, "RecordButton") : record);
                await Until(() => !input.IsRecording && !input.IsFinalizing && input.SavedPath is { } path &&
                    File.Exists(path) && !clips.Contains(path), "AVFoundation clip finalized");
                clips.Add(input.SavedPath!);
                long stopped = Displayed();
                await Until(() => Displayed() >= stopped + 3 && record.IsEnabled, "preview continues after camera clip");
            }
            if (externalCommands != null)
            {
                Press((Button)Part(externalCommands, "ExitButton"));
                await Until(() => monitor.GetType().GetField("externalPreview", Members)!.GetValue(monitor) == null &&
                    input.IsCapturing && record.IsEnabled, "closing AppKit preview keeps the camera open");
            }
            if (withAudio)
            {
                Press(record);
                await Until(() => input.IsRecording, "clip with removable microphone");
                long start = input.ReceivedUnits;
                await Until(() => input.ReceivedUnits >= start + 6, "accepted audio before disconnection");
                Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_audio_disconnect"))();
                await Until(() => !record.IsEnabled && !input.IsRecording && !input.IsFinalizing &&
                    input.AudioInfo == null && File.Exists(input.RecordingReportPath), "audio failure preserves clip report");
                var spectrum = Part(Part(monitor, "InstrumentDeck"), "SpectrumBody");
                await Until(() => ((Microsoft.UI.Xaml.Shapes.Polyline)Part(spectrum, "SpectrumTrace")).Points.Count == 0 &&
                    ((TextBlock)Part(spectrum, "SpectrumMaxFrequency")).Text == "—", "disconnected microphone cleared the spectrum");
                long held = Displayed();
                await Until(() => Displayed() >= held + 3 && !input.CanRecord, "video continues after microphone disconnect");
                using var report = await CopyCameraDiagnosticsAsync((Button)Part(Part(card, "FormatDetails"), "CopyDiagnosticsButton"));
                CheckCameraReport(report.RootElement.GetProperty("Preview"), "active", unreadable: false, audio: true, audioFailed: true);
            }
            Press(preview);
            await Until(() => !input.IsCapturing && preview.IsEnabled, "AVFoundation session closed");
            StudioWindowContract.CheckDeinterlace(filter, settingsFilter, false, "BobWeave2x");
            await CheckStoppedCameraReportAsync(Part(card, "FormatDetails"), unreadable: false, audio: withAudio, audioFailed: withAudio);
            if (opens() != before + 1) throw new InvalidDataException("Camera reopened between recordings.");
        }
        finally { release.TrySetResult(); }
        await Until(() => checks.Completion.IsCompleted, "both camera QC jobs finished");
        File.WriteAllText(Path.Combine(Evidence, withAudio ? "pcm-clips.json" : "clips.json"), JsonSerializer.Serialize(clips));
    }
}
