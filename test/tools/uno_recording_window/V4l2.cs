using System.Runtime.InteropServices.WindowsRuntime;
using CaptureRack.Monitoring.Session;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

public static partial class StartupHook
{
    private static async Task<JsonDocument> CopyCameraDiagnosticsAsync(Button button)
    {
        // On macOS Uno posts SetContent to the main dispatcher. Verify a fresh system pasteboard write.
        string marker = Guid.NewGuid().ToString();
        var package = new DataPackage();
        package.SetText(marker);
        Clipboard.SetContent(package);
        await ReadClipboardAsync(text => text == marker);
        Press(button);
        return JsonDocument.Parse(await ReadClipboardAsync(text => text != marker));
    }

    private static async Task StopCameraDuringReportAsync(ILiveMediaSource source, FrameworkElement card, bool closing)
    {
        string marker = Guid.NewGuid().ToString();
        var package = new DataPackage();
        package.SetText(marker);
        Clipboard.SetContent(package);
        await ReadClipboardAsync(text => text == marker);
        var busy = Part(card, "BusyBar");
        var copy = (Button)Part(Part(card, "FormatDetails"), "CopyDiagnosticsButton");
        bool stopped = false;
        Task completion = Task.CompletedTask;
        void StopAtQueryStart(object? sender, EventArgs args)
        {
            if (stopped || busy.Visibility != Visibility.Visible) return;
            stopped = true;
            if (closing) completion = source.StopForCloseAsync();
            else source.StopPreview();
        }
        source.StateChanged += StopAtQueryStart;
        try { Press(copy); }
        finally { source.StateChanged -= StopAtQueryStart; }
        if (!stopped) throw new InvalidDataException("The diagnostic read did not start.");
        await completion.WaitAsync(TimeSpan.FromSeconds(10));
        await Until(() => !source.IsCapturing && busy.Visibility == Visibility.Collapsed && copy.IsEnabled,
            "release camera and pending diagnostics");
        // Let a posted Uno clipboard write reach the native pasteboard before checking the sentinel.
        await Task.Yield();
        if (await Clipboard.GetContent().GetTextAsync() != marker)
            throw new InvalidDataException("A stopped camera query replaced the clipboard.");
    }

    private static async Task<string> ReadClipboardAsync(Func<string, bool> matches)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            var current = Clipboard.GetContent();
            if (current.Contains(StandardDataFormats.Text))
            {
                string text = await current.GetTextAsync();
                if (matches(text)) return text;
            }
            await Task.Delay(30);
        }
        throw new TimeoutException("The system clipboard did not publish the expected camera diagnostic text.");
    }

    private static void CheckCameraConfiguration(JsonElement report)
    {
        var formats = report.GetProperty("SelectedFormats");
        if (!JsonElement.DeepEquals(formats.GetProperty("Video"), report.GetProperty("SelectedVideo")) ||
            !JsonElement.DeepEquals(formats.GetProperty("Audio"), report.GetProperty("SelectedAudio")) ||
            !Version.TryParse(report.GetProperty("ApplicationVersion").GetString(), out _) ||
            report.GetProperty("DeviceQueryFailure").ValueKind != JsonValueKind.Null ||
            report.GetProperty("FormatDiscovery").GetProperty("Failure").ValueKind != JsonValueKind.Null ||
            report.GetProperty("FormatDiscovery").GetProperty("AdvertisedFormatCount").GetInt32() < 2 ||
            report.GetProperty("CameraControlFailure").ValueKind != JsonValueKind.Null ||
            !report.GetProperty("CameraControls").EnumerateArray().Any(control => control.GetProperty("Id").GetString() == "Focus"))
            throw new InvalidDataException("The report lost the inspected camera configuration.");
        var route = report.GetProperty("InputRoute");
        if (OperatingSystem.IsMacOS() ? route.ValueKind != JsonValueKind.Null :
            route.GetProperty("index").GetUInt32() != 1 || route.GetProperty("name").GetString() != "S-Video")
            throw new InvalidDataException("The report did not identify the routed video input.");
    }

    private static async Task CheckControlReadFailureAsync(FrameworkElement details)
    {
        using var doc = await CopyCameraDiagnosticsAsync((Button)Part(details, "CopyDiagnosticsButton"));
        var root = doc.RootElement;
        if (root.GetProperty("CameraControls").ValueKind != JsonValueKind.Null ||
            string.IsNullOrWhiteSpace(root.GetProperty("CameraControlFailure").GetString()) ||
            !root.GetProperty("Sample").GetProperty("Sample").GetProperty("Complete").GetBoolean() ||
            root.GetProperty("FormatDiscovery").GetProperty("Failure").ValueKind != JsonValueKind.Null)
            throw new InvalidDataException("A failed control read obscured the successful format and sample checks.");
    }

    private static async Task CheckPcmInspectionAsync(FrameworkElement details, bool sample, bool expectAudio)
    {
        var button = (Button)Part(details, sample ? "SampleButton" : "NegotiateButton");
        Press(button);
        await Until(() => button.IsEnabled && ((TextBlock)Part(details, "NegotiatedText")).Text.Contains(
            expectAudio ? "PCM" : "Audio", StringComparison.Ordinal), "video and microphone inspection");
        using var doc = await CopyCameraDiagnosticsAsync((Button)Part(details, "CopyDiagnosticsButton"));
        var check = doc.RootElement.GetProperty(sample ? "Sample" : "Negotiation");
        if (check.GetProperty("Failure").ValueKind != JsonValueKind.Null ||
            check.GetProperty("Negotiated").ValueKind != JsonValueKind.Object ||
            (check.GetProperty("Sample").ValueKind == JsonValueKind.Object) != sample ||
            check.TryGetProperty("AudioFailure", out _) == expectAudio ||
            check.TryGetProperty("NegotiatedAudio", out var format) != expectAudio ||
            check.TryGetProperty("AudioSample", out var pcm) != (expectAudio && sample))
            throw new InvalidDataException("Independent video and PCM evidence disagreed with the requested inspection: " + check);
        if (expectAudio && (format.GetProperty("Channels").GetInt32() != 2 || format.GetProperty("SampleRateHz").GetInt32() != 48000))
            throw new InvalidDataException("The selected microphone did not negotiate stereo 48 kHz.");
        if (sample)
        {
            var audioPackets = check.GetProperty("AudioPackets");
            var count = audioPackets.GetProperty("Samples").GetInt64();
            var text = ((TextBlock)Part(details, "SampleText")).Text;
            if (check.TryGetProperty("FirstAudioPacket", out var firstPcm) != expectAudio ||
                (expectAudio && !JsonElement.DeepEquals(firstPcm, pcm)))
                throw new InvalidDataException("The exported first audio packet disagreed with PCM evidence: " + check);
            if ((count > 0) != expectAudio || !text.Contains($"Audio · {count:N0} packets") ||
                text.Contains("First Audio packet") != expectAudio ||
                (expectAudio && audioPackets.GetProperty("First").GetProperty("Bytes").GetInt32() != pcm.GetProperty("Bytes").GetInt32()))
                throw new InvalidDataException("The manual PCM panel disagreed with the observed packets: " + text);
        }
        if (sample && expectAudio &&
            (pcm.GetProperty("Frames").GetInt32() <= 0 || pcm.GetProperty("Bytes").GetInt32() !=
                pcm.GetProperty("Frames").GetInt32() * 2 * (format.GetProperty("BitDepth").GetInt32() / 8)))
            throw new InvalidDataException("The PCM packet size disagreed with its negotiated format.");
    }

    private static async Task CheckIdleCameraDetailsAsync(FrameworkElement details, string size, bool opaque = false)
    {
        var negotiate = (Button)Part(details, "NegotiateButton");
        var sample = (Button)Part(details, "SampleButton");
        var advertised = (TextBlock)Part(details, "AdvertisedText");
        var actual = (TextBlock)Part(details, "NegotiatedText");
        var received = (TextBlock)Part(details, "SampleText");
        if (!advertised.Text.Contains(size) || actual.Text != "Not tested" || received.Text != "Not tested")
            throw new InvalidDataException("Driver-advertised and untested formats were conflated.");
        Press(negotiate);
        await Until(() => negotiate.IsEnabled && actual.Text.Contains(size), "camera negotiation result: " + size);
        if (received.Text != "Not tested") throw new InvalidDataException("Negotiation reported a sampled frame.");
        Press(sample);
        await Until(() => sample.IsEnabled && received.Text.Contains(" B"), "camera sample readback: " + size);
        using var report = await CopyCameraDiagnosticsAsync((Button)Part(details, "CopyDiagnosticsButton"));
        await Until(() => ((TextBlock)Part(details, "CopyDiagnosticsLabel")).Text == "Copied", "camera diagnostic copy feedback");
        var root = report.RootElement;
        CheckCameraConfiguration(root);
        var inspection = root.GetProperty("Sample");
        var packets = inspection.GetProperty("VideoPackets");
        var count = packets.GetProperty("Samples").GetInt64();
        if (!JsonElement.DeepEquals(packets.GetProperty("First"), inspection.GetProperty("FirstVideoPacket")) ||
            root.GetProperty("Negotiation").TryGetProperty("FirstVideoPacket", out _) ||
            root.GetProperty("Negotiation").TryGetProperty("FirstAudioPacket", out _))
            throw new InvalidDataException("The report mixed negotiated streams and delivered packets: " + inspection);
        var negotiation = root.GetProperty("Negotiation");
        if (negotiation.TryGetProperty("InputVideoSequence", out _) || negotiation.TryGetProperty("VideoOutputDrops", out _))
            throw new InvalidDataException("A negotiation-only report contains sample-window drop evidence.");
        if (OperatingSystem.IsLinux())
        {
            var sequence = inspection.GetProperty("InputVideoSequence");
            var gaps = sequence.GetProperty("missingFrames");
            var label = gaps.ValueKind == JsonValueKind.Null ? "Not reported" : gaps.GetInt64().ToString("N0");
            if (sequence.GetProperty("numberedFrames").GetInt64() != count ||
                !received.Text.Contains($"Sequence gaps (frames) · {label}") || inspection.TryGetProperty("VideoOutputDrops", out _))
                throw new InvalidDataException("Manual V4L2 sequence evidence disagreed with the panel: " + received.Text);
        }
        else if (OperatingSystem.IsMacOS() &&
            (!received.Text.Contains($"Video output drop notifications · {inspection.GetProperty("VideoOutputDrops").GetInt64():N0}") ||
             inspection.TryGetProperty("InputVideoSequence", out _)))
            throw new InvalidDataException("Manual AVFoundation output drops disagreed with the panel: " + received.Text);
        if (count < 1 || !received.Text.Contains($"Video · {count:N0} packets") ||
            !received.Text.Contains("Driver-reported drops · Not reported") || !received.Text.Contains("First Video packet") ||
            packets.GetProperty("First").GetProperty("Bytes").GetInt32() != inspection.GetProperty("Sample").GetProperty("Bytes").GetInt32() ||
            inspection.TryGetProperty("AudioPackets", out _) != received.Text.Contains("Audio · "))
            throw new InvalidDataException("The manual video panel disagreed with the captured samples: " + received.Text);
        if (root.GetProperty("Negotiation").GetProperty("Sample").ValueKind != JsonValueKind.Null ||
            root.GetProperty("Negotiation").GetProperty("Negotiated").GetProperty("Size").GetProperty("Width").GetUInt32() == 0 ||
            root.GetProperty("Sample").GetProperty("Sample").GetProperty("Complete").ValueKind != (opaque ? JsonValueKind.Null : JsonValueKind.True) ||
            root.GetProperty("Preview").ValueKind != JsonValueKind.Null)
            throw new InvalidDataException("Copied camera diagnostics did not match the idle sample.");
    }

    private static async Task CheckRestoredCameraAsync(FrameworkElement monitor, FrameworkElement card,
        string size, string rate, string encoding, string microphone)
    {
        string? Label(string name)
        {
            var item = ((ComboBox)Part(card, name)).SelectedItem;
            return item?.GetType().GetProperty("Label")?.GetValue(item) as string;
        }
        var audio = ((ComboBox)Part(card, "AudioSourcePicker")).SelectedItem;
        var value = audio?.GetType().GetProperty("Value")?.GetValue(audio);
        if (Label("ResolutionPicker") != size || Label("FrameRatePicker") != rate || Label("ColorSpacePicker") != encoding ||
            value?.GetType().GetProperty("Id")?.GetValue(value) as string != microphone)
            throw new InvalidDataException("Camera or microphone selection did not survive restart.");
        var source = (ILiveMediaSource)monitor.GetType().GetField("camera", Members)!.GetValue(monitor)!;
        var commands = (FrameworkElement)monitor.GetType().GetProperty("CaptureCommands", Members)!.GetValue(monitor)!;
        var record = (Button)commands.FindName("RecordButton");
        Press((Button)commands.FindName("StartButton"));
        await Until(() => source.DecodedFrames >= 3 && source.AudioInfo?.Channels == 2 && record.IsEnabled, "restored camera delivers video and stereo PCM");
        Press(record);
        await Until(() => source.IsRecording, "recording the restored inputs");
        long start = source.ReceivedUnits;
        await Until(() => source.ReceivedUnits >= start + 10, "restored camera frames");
        Press(record);
        await Until(() => !source.IsRecording && !source.IsFinalizing && File.Exists(source.SavedPath), "finalized restored camera clip");
        File.WriteAllText(Path.Combine(Evidence, "restored-camera.json"), JsonSerializer.Serialize(source.SavedPath));
    }

    private static async Task CheckLiveCameraDetailsAsync(FrameworkElement details, bool firstComplete)
    {
        var sample = (Button)Part(details, "SampleButton");
        var negotiate = (Button)Part(details, "NegotiateButton");
        var copy = (Button)Part(details, "CopyDiagnosticsButton");
        if (sample.IsEnabled || negotiate.IsEnabled || !copy.IsEnabled)
            throw new InvalidDataException("Active camera inspection commands changed.");
        using var report = await CopyCameraDiagnosticsAsync(copy);
        CheckCameraConfiguration(report.RootElement);
        var preview = report.RootElement.GetProperty("Preview");
        CheckCameraReport(preview, "active", unreadable: !firstComplete, audio: false);
        if (((TextBlock)Part(details, "SampleText")).Text.Contains("Incomplete or invalid video sample") == firstComplete ||
            preview.GetProperty("FirstSample").GetProperty("Complete").GetBoolean() != firstComplete ||
            preview.GetProperty("Received").GetInt64() < 2 || preview.GetProperty("Decoded").GetInt64() < 1)
            throw new InvalidDataException("Active camera diagnostics lost the actual stream.");
    }

    private static void CheckCameraReport(JsonElement preview, string state, bool unreadable, bool audio, bool audioFailed = false)
    {
        var packet = preview.GetProperty("FirstVideoPacket");
        var previous = preview.GetProperty("FirstSample");
        foreach (var name in new[] { "Bytes", "Start", "End", "Discontinuity" })
            if (!JsonElement.DeepEquals(packet.GetProperty(name), previous.GetProperty(name)))
                throw new InvalidDataException($"First video packet {name} changed in the {state} report: {preview}");
        var pcm = preview.GetProperty("NegotiatedAudio");
        if (preview.TryGetProperty("FirstAudioSample", out var first) != audio ||
            (audio && (first.GetProperty("Frames").GetInt32() <= 0 || first.GetProperty("Bytes").GetInt32() !=
                first.GetProperty("Frames").GetInt32() * pcm.GetProperty("Channels").GetInt32() * (pcm.GetProperty("BitDepth").GetInt32() / 8))) ||
            preview.TryGetProperty("AudioFailure", out var error) != audioFailed ||
            (audioFailed && string.IsNullOrWhiteSpace(error.GetString())) ||
            preview.GetProperty("State").GetString() != state ||
            !JsonElement.DeepEquals(preview.GetProperty("NegotiatedVideo"), preview.GetProperty("Format")) ||
            preview.GetProperty("Format").ValueKind != JsonValueKind.Object ||
            preview.GetProperty("ReceivedFrames").GetInt64() != preview.GetProperty("Received").GetInt64() ||
            preview.GetProperty("DecodedFrames").GetInt64() != preview.GetProperty("Decoded").GetInt64() ||
            preview.GetProperty("DecodedFrames").GetInt64() == 0 ||
            (preview.GetProperty("UnreadableFrames").GetInt64() > 0) != unreadable ||
            (audio ? pcm.GetProperty("Channels").GetInt32() != 2 : pcm.ValueKind != JsonValueKind.Null) ||
            preview.GetProperty("Failure").ValueKind != JsonValueKind.Null)
            throw new InvalidDataException($"Invalid camera diagnostic for {state}: {preview}");
    }

    private static async Task CheckChangedCameraAudioAsync(FrameworkElement details, string? expectedAudio)
    {
        using var report = await CopyCameraDiagnosticsAsync((Button)Part(details, "CopyDiagnosticsButton"));
        var root = report.RootElement;
        if (root.GetProperty("SelectedAudio").GetString() != expectedAudio ||
            root.GetProperty("Preview").ValueKind != JsonValueKind.Null ||
            root.GetProperty("Negotiation").ValueKind != JsonValueKind.Null ||
            root.GetProperty("Sample").ValueKind != JsonValueKind.Null ||
            ((TextBlock)Part(details, "NegotiatedText")).Text != "Not tested" ||
            ((TextBlock)Part(details, "SampleText")).Text != "Not tested")
            throw new InvalidDataException("The new audio selection retained evidence from the previous input.");
    }

    private static async Task CheckStoppedCameraReportAsync(FrameworkElement details, bool unreadable, bool audio, bool audioFailed = false)
    {
        using var report = await CopyCameraDiagnosticsAsync((Button)Part(details, "CopyDiagnosticsButton"));
        var preview = report.RootElement.GetProperty("Preview");
        CheckCameraReport(preview, "cancelled", unreadable, audio, audioFailed);
        var format = preview.GetProperty("Format").GetProperty("Encoding").GetString()!;
        int bytes = preview.GetProperty("FirstSample").GetProperty("Bytes").GetInt32();
        var negotiated = ((TextBlock)Part(details, "NegotiatedText")).Text;
        var samples = ((TextBlock)Part(details, "SampleText")).Text;
        if (!negotiated.StartsWith(format + " · ", StringComparison.Ordinal) ||
            !samples.StartsWith($"{bytes:N0} B · ", StringComparison.Ordinal) ||
            samples.Contains("Incomplete or invalid video sample") == preview.GetProperty("FirstSample").GetProperty("Complete").GetBoolean() ||
            (audio && !samples.Contains($"Audio · {preview.GetProperty("FirstAudioSample").GetProperty("Bytes").GetInt32():N0} B")))
            throw new InvalidDataException($"Stopped camera details disagree with the last preview: {negotiated}, {samples}");
    }

    private static async Task CheckCameraListeningAsync(FrameworkElement monitor)
    {
        var meter = Part(monitor, "AudioPanel");
        var mute = (Button)Part(Part(monitor, "MonitorOptions"), "AudioMonitorMuteButton");
        string? Status() => ToolTipService.GetToolTip(meter) as string;
        if (Status() != "Muted") Press(mute);
        await Until(() => Status() == "Muted", "muted camera monitor");
        Press(mute);
        await Until(() => Status() == "Listening", "camera playback endpoint is rendering");
        var selectOutput = monitor.GetType().GetMethod("SetSpeakerDevice", Members)!;
        void Select(string id) => selectOutput.Invoke(monitor, [new CaptureRack.Audio.PlaybackDevice(id, id)]);
        Select("CaptureRack-absent-test-output");
        await Until(() => Status()?.Contains("unavailable", StringComparison.OrdinalIgnoreCase) == true, "selected speaker unavailable");
        Select("");
        await Until(() => Status() == "Listening", "camera output recovered on the default endpoint");
        Press(mute);
        await Until(() => Status() == "Muted", "mute camera while input PCM continues");
    }

    private static void InstallV4l2Fixture()
    {
        var handle = NativeLibrary.Load(Path.Combine(Evidence, "catalog.so"));
        NativeLibrary.SetDllImportResolver(Assembly.Load("CaptureRack.Camera"),
            (name, _, _) => name == "libc" ? handle : IntPtr.Zero);
    }

    private static async Task ExerciseV4l2Async(FrameworkElement page, string mode)
    {
        if (mode != "restore") await ChooseSourceAsync(page, "V4L2");
        var monitor = (FrameworkElement)Part(page, "MonitorContent");
        var card = (FrameworkElement)((ContentPresenter)Part(monitor, "CameraInspector")).Content;
        var input = monitor.GetType().GetField("camera", Members)!.GetValue(monitor)!;
        if (mode != "real") input.GetType().GetMethod("Refresh", Members)!.Invoke(input, [Path.Combine(Evidence, "dev")]);
        var devices = (ComboBox)Part(card, "DevicePicker");
        var busy = Part(card, "BusyBar");
        await Until(() => busy.Visibility == Visibility.Collapsed, "Linux discovery");
        if (devices.IsEnabled != (devices.Items.Count > 0) || !((Button)Part(card, "RefreshButton")).IsEnabled)
            throw new InvalidDataException("Device selection and refresh did not recover after discovery.");
        var status = ((TextBlock)Part(card, "NoticeTitle")).Text;
        if (mode == "restore")
        {
            await CheckRestoredCameraAsync(monitor, card, "720 × 480", "29.97 fps", "YUYV", "CaptureRackB.monitor");
            if (((ComboBox)Part(card, "VideoSourcePicker")).SelectedIndex != 1)
                throw new InvalidDataException("The previous S-Video connector was not restored.");
            return;
        }
        if (mode == "empty")
        {
            if (((FontIcon)Part(card, "NoticeIcon")).Glyph != "\uE946" || devices.Items.Count != 0 || status != "No V4L2 video capture devices found.")
                throw new InvalidOperationException("Empty video device list: " + status);
        }
        else if (mode == "fixture")
        {
            var errors = ((TextBlock)Part(card, "NoticeMessage")).Text;
            if (((FontIcon)Part(card, "NoticeIcon")).Glyph != "\uE7BA")
                throw new InvalidDataException("A usable camera with a discovery error did not show a warning.");
            if (devices.Items.Count != 1 || !errors.Contains("/dev/video197") || errors.Contains("/dev/video198") || errors.Contains("/dev/video199"))
                throw new InvalidOperationException($"Node filtering and access error: {devices.Items.Count}, {errors}");
            var size = (ComboBox)Part(card, "ResolutionPicker");
            var rate = (ComboBox)Part(card, "FrameRatePicker");
            var color = (ComboBox)Part(card, "ColorSpacePicker");
            string Label(object? item) => item?.GetType().GetProperty("Label")?.GetValue(item)?.ToString() ?? "";
            var connectors = (ComboBox)Part(card, "VideoSourcePicker");
            if (connectors.Items.Count != 2 || connectors.SelectedIndex != 0 || size.Items.Count != 1)
                throw new InvalidDataException("Composite input or its available formats were not reported.");
            connectors.SelectedIndex = 1;
            await Until(() => busy.Visibility == Visibility.Collapsed && connectors.SelectedIndex == 1 && size.Items.Count > 1,
                "S-Video format enumeration after routing");
            if (Label(size.SelectedItem) != "720 × 480" || Label(color.SelectedItem) != "YUYV" || Label(rate.SelectedItem) != "29.97 fps")
                throw new InvalidOperationException("Default controls did not match the driver format.");
            var details = Part(card, "FormatDetails");
            Press((Button)Part(details, "DetailsToggleButton"));
            var previewNotice = Part(card, "PreviewUnavailableBanner");
            var sampleCheck = (Button)Part(details, "SampleButton");
            var formatCheck = (Button)Part(details, "NegotiateButton");
            color.SelectedItem = color.Items.Cast<object>().Single(o => Label(o) == "H264");
            CheckCaptureActions(true, true);
            await CheckPacketInspectionAsync(card, (ILiveMediaSource)input, "720 × 480", "H264");
            color.SelectedItem = color.Items.Cast<object>().Single(o => Label(o) == "ZZZZ");
            await CheckPacketInspectionAsync(card, (ILiveMediaSource)input, "720 × 480", "ZZZZ", opaque: true);
            color.SelectedItem = color.Items.Cast<object>().Single(o => Label(o) == "YUYV");
            if (previewNotice.Visibility != Visibility.Collapsed || !sampleCheck.IsEnabled || !formatCheck.IsEnabled)
                throw new InvalidDataException("The preview warning or disabled actions survived a switch to YUYV.");
            var source = (ILiveMediaSource)input;
            color.SelectedItem = color.Items.Cast<object>().Single(o => Label(o) == "MPG2");
            await CheckRecordOnlyCameraAsync(page, monitor, card, source, "720 × 480");
            color.SelectedItem = color.Items.Cast<object>().Single(o => Label(o) == "YUYV");
            await CheckIdleCameraDetailsAsync(details, "720 × 480");
            var fixture = NativeLibrary.Load(Path.Combine(Evidence, "catalog.so"));
            var denyRead = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(fixture, "fixture_deny_read"));
            bool sawLockedQuery = false;
            void ObserveReportQuery(object? sender, EventArgs args)
            {
                if (busy.Visibility == Visibility.Visible)
                {
                    CheckCaptureActions(false, false);
                    sawLockedQuery = true;
                }
            }
            source.StateChanged += ObserveReportQuery;
            denyRead(1);
            try { await CheckControlReadFailureAsync(details); }
            finally
            {
                source.StateChanged -= ObserveReportQuery;
                denyRead(0);
            }
            if (!sawLockedQuery) throw new InvalidDataException("The camera report query never locked the source controls.");
            CheckCaptureActions(true, true);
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
            void CheckCaptureActions(bool edit, bool copy)
            {
                if (devices.IsEnabled != edit || ((Button)Part(card, "RefreshButton")).IsEnabled != edit ||
                    size.IsEnabled != edit || connectors.IsEnabled != edit || ((Button)Part(details, "CopyDiagnosticsButton")).IsEnabled != copy)
                    throw new InvalidDataException($"Unexpected camera actions, expected source edits={edit}, report={copy}.");
            }
            var settings = Part(card, "CameraSettings");
            var property = (ComboBox)Part(settings, "CameraControlPicker");
            var automatic = (CheckBox)Part(settings, "CameraControlAuto");
            var value = (Slider)Part(settings, "CameraControlValue");
            var apply = (Button)Part(settings, "ApplyCameraControlButton");
            var reset = (Button)Part(settings, "ResetCameraControlButton");
            var focusValue = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(fixture, "fixture_focus"));
            var focusMode = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(fixture, "fixture_auto_focus"));
            var exposureMode = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(fixture, "fixture_exposure_mode"));
            Press((Button)Part(settings, "CameraControlsToggleButton"));
            await Until(() => property.Items.Count == 6 && apply.IsEnabled, "camera property enumeration");
            void SelectProperty(string label) => property.SelectedItem = property.Items.Cast<object>().Single(o => Label(o) == label);
            if (automatic.IsChecked != true || value.IsEnabled || exposureMode() != 3) throw new InvalidDataException("Exposure priority was lost.");
            automatic.IsChecked = false;
            Press(apply);
            await Until(() => apply.IsEnabled && exposureMode() == 1, "manual exposure");
            automatic.IsChecked = true;
            Press(apply);
            await Until(() => apply.IsEnabled && exposureMode() == 3, "supported automatic exposure menu entry");
            foreach (var (name, target) in new[] { ("Pan", -7200), ("Tilt", 3600), ("Iris", 10) })
            {
                SelectProperty(name);
                if (!value.IsEnabled || automatic.Visibility != Visibility.Collapsed) throw new InvalidDataException(name + " is manual only.");
                value.Value = target;
                Press(apply);
                await Until(() => apply.IsEnabled && value.Value == target, name + " write");
                Press(reset);
                await Until(() => apply.IsEnabled && value.Value == (name == "Iris" ? 4 : 0), name + " reset");
            }
            SelectProperty("Focus");
            automatic.IsChecked = false;
            value.Value = 85;
            Press(apply);
            await Until(() => apply.IsEnabled && ((TextBlock)Part(card, "NoticeMessage")).Text.Contains("V4L2 rejected"), "rejected focus write");
            if (((FontIcon)Part(card, "NoticeIcon")).Glyph != "\uE783") throw new InvalidDataException("A rejected camera write did not show an error.");
            if (focusMode() != 1 || focusValue() != 25) throw new InvalidDataException("Manual switch was not rolled back.");
            value.Value = 55;
            Press(apply);
            await Until(() => apply.IsEnabled && focusMode() == 0 && focusValue() == 55, "idle focus readback");
            if (((FontIcon)Part(card, "NoticeIcon")).Glyph != "\uE7BA")
                throw new InvalidDataException("A successful focus write did not restore the discovery warning.");
            var commands = (FrameworkElement)monitor.GetType().GetProperty("CaptureCommands", Members)!.GetValue(monitor)!;
            var preview = (Button)commands.FindName("StartButton");
            var record = (Button)commands.FindName("RecordButton");
            ((TextBox)Part(monitor, "OutputDirectory")).Text = Evidence;
            var clips = new List<string>();
            var checks = RecordingQc(page);
            bool holdQc = true;
            var release = HoldQc(checks);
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
                    if (resolution == "1280 × 720")
                        await StartWithUnreadableCameraFramesAsync(monitor, source, preview, fixture);
                    else Press(preview);
                    await Until(() => source.DecodedFrames >= 3 && Displayed() >= 2 && record.IsEnabled,
                        "live V4L2 picture and recording readiness: " + resolution);
                    StudioWindowContract.CheckPlaceholder(Part(monitor, "IdlePreview"), false, false);
                    CheckCaptureActions(false, true);
                    Window? external = null;
                    FrameworkElement? externalCommands = null;
                    if (resolution == "1280 × 720")
                    {
                        denyRead(1);
                        try { await CheckLiveCameraDetailsAsync(details, firstComplete: false); }
                        finally { denyRead(0); }
                        long prior = source.DecodedFrames;
                        Press(reset);
                        await Until(() => apply.IsEnabled && focusValue() == 25 && value.Value == 25 && source.DecodedFrames > prior,
                            "live focus reset on the streaming descriptor");
                        await CheckCameraFullscreenAsync(monitor, Displayed);
                    }
                    if (resolution == "720 × 480" && Environment.GetEnvironmentVariable("CAPTURERACK_TEST_DUAL_DISPLAY") == "1")
                    {
                        var picture = Part(Part(monitor, "MonitorViewport"), "MonitorPicture");
                        var mainImage = (Image)Part(Part(picture, "PictureLayers"), "PreviewImage");
                        Press((Button)Part(picture, "PreviewFullscreenButton"));
                        var switchDisplay = (Button)Part(Part(monitor, "FullCommands"), "SwitchDisplayButton");
                        await Until(() => switchDisplay.Visibility == Visibility.Visible, "second RandR monitor offered");
                        Press(switchDisplay);
                        await Until(() => monitor.GetType().GetField("externalPreview", Members)?.GetValue(monitor) is Window,
                            "external camera window");
                        external = (Window)monitor.GetType().GetField("externalPreview", Members)!.GetValue(monitor)!;
                        var root = (FrameworkElement)external.Content;
                        externalCommands = Part(Part(root, "MiniBar"), "Commands");
                        var image = (Image)Part(Part(root, "PictureLayers"), "PreviewImage");
                        await Until(() => !ReferenceEquals(root.XamlRoot, monitor.XamlRoot) &&
                            Part(monitor, "Toolbar").Visibility == Visibility.Visible && image.Source != null &&
                            ReferenceEquals(image.Source, mainImage.Source) && record.IsEnabled, "two windows with one live camera");
                        async Task<byte[]> RenderPreviewAsync()
                        {
                            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                            await bitmap.RenderAsync(image, 32, 24);
                            return (await bitmap.GetPixelsAsync()).ToArray();
                        }
                        await Until(() => image.IsLoaded && image.ActualWidth > 0 && image.ActualHeight > 0, "arranged external picture");
                        var firstPixels = await RenderPreviewAsync();
                        long before = Displayed();
                        await Until(() => Displayed() >= before + 8, "advancing YUYV in separate window");
                        var nextPixels = await RenderPreviewAsync();
                        if (firstPixels.Length == 0 || firstPixels.Length != nextPixels.Length || firstPixels.SequenceEqual(nextPixels))
                            throw new InvalidDataException($"External preview pixels did not advance: {firstPixels.Length}/{nextPixels.Length} bytes, {Convert.ToHexString(firstPixels.Take(4).ToArray())} / {Convert.ToHexString(nextPixels.Take(4).ToArray())}, {image.ActualWidth}x{image.ActualHeight}");

                        var studioWindow = (Window)Application.Current.GetType().GetField("window", Members)!.GetValue(Application.Current)!;
                        var host = page.GetType().GetField("displays", Members)!.GetValue(page)!;
                        var targetBounds = (Windows.Graphics.RectInt32)host.GetType().GetField("target", Members)!.GetValue(host)!;
                        var studioPos = studioWindow.AppWindow.Position;
                        await Until(() => external.AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen &&
                            external.AppWindow.Size.Width == targetBounds.Width && external.AppWindow.Position.X == targetBounds.X,
                            "fullscreen covers selected RandR monitor");
                        var fullPos = external.AppWindow.Position;
                        File.WriteAllText(Path.Combine(Evidence, "display-positions.json"),
                            JsonSerializer.Serialize(new { studioX = studioPos.X, studioY = studioPos.Y, targetX = targetBounds.X, previewX = fullPos.X, previewY = fullPos.Y }));
                        using var geometryTool = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xwininfo")
                        {
                            ArgumentList = { "-name", "CaptureRack Preview" }, UseShellExecute = false, RedirectStandardOutput = true
                        })!;
                        File.WriteAllText(Path.Combine(Evidence, "display-x11.txt"), await geometryTool.StandardOutput.ReadToEndAsync());
                        await geometryTool.WaitForExitAsync();
                        if ((studioPos.X + studioWindow.AppWindow.Size.Width / 2 < 1400) ==
                            (fullPos.X + external.AppWindow.Size.Width / 2 < 1400) ||
                            external.AppWindow.Size.Width != 1400)
                            throw new InvalidDataException($"Studio at {studioPos.X}, external at {fullPos.X} width {external.AppWindow.Size.Width}");
                    }
                    string folder = resolution == "1280 × 720" ? await CheckCameraFolderAsync(monitor, source, record) : Evidence;
                    ((TextBox)Part(monitor, "OutputDirectory")).Text = folder;
                    for (int i = 0; i < 2; i++)
                    {
                        var previewName = ((TextBlock)Part(Part(monitor, "OutputCard"), "RecordingFilenamePreview")).Text;
                        Press(i == 1 && externalCommands != null ? (Button)Part(externalCommands, "RecordButton") : record);
                        await Until(() => source.IsRecording, "V4L2 clip start");
                        CheckCaptureActions(false, false);
                        if (Part(card, "OpenRecordingReportButton").Visibility == Visibility.Visible ||
                            Part(card, "RecordingHintBanner").Visibility == Visibility.Visible)
                            throw new InvalidDataException("The active camera clip exposed a hint or a previous report.");
                        if (apply.IsEnabled || property.IsEnabled) throw new InvalidDataException("Camera controls enabled during recording.");
                        if (i == 1 && holdQc)
                        {
                            if (!await checks.UsesReportPathsAsync(clips[0]))
                                throw new InvalidOperationException("The first clip was not queued for independent QC.");
                            holdQc = false;
                            release.TrySetResult();
                        }
                        var first = Displayed();
                        await Until(() => Displayed() >= first + 6, "V4L2 picture during clip");
                        Press(i == 0 && externalCommands != null ? (Button)Part(externalCommands, "RecordButton") : record);
                        await Until(() => !source.IsFinalizing && !source.IsRecording &&
                            source.SavedPath is { } saved && File.Exists(saved) && !clips.Contains(saved), "V4L2 clip publication");
                        ClipFilenameCheck.Verify(previewName, source.SavedPath!);
                        if (Path.GetDirectoryName(source.SavedPath) != folder)
                            throw new InvalidDataException("The camera published outside the selected directory.");
                        await CheckCameraReportButtonAsync(card, source.RecordingReportPath!);
                        clips.Add(source.SavedPath!);
                        var held = Displayed();
                        await Until(() => Displayed() >= held + 3 && record.IsEnabled, "V4L2 preview after stop");
                        CheckCaptureActions(false, true);
                    }
                    if (externalCommands != null)
                    {
                        Press((Button)Part(externalCommands, "ExitButton"));
                        await Until(() => monitor.GetType().GetField("externalPreview", Members)!.GetValue(monitor) == null &&
                            source.IsCapturing && record.IsEnabled, "exit only the secondary preview");
                    }
                    await StopCameraDuringReportAsync(source, card, closing: resolution == "1280 × 720");
                    await Until(() => !source.IsCapturing && preview.IsEnabled, "release V4L2 stream");
                    CheckCaptureActions(true, true);
                    await CheckStoppedCameraReportAsync(details, unreadable: resolution == "1280 × 720", audio: false);
                }
            }
            finally { if (holdQc) release.TrySetResult(); }
            await Until(() => checks.Completion.IsCompleted, "all camera clip checks completed");
            File.WriteAllText(Path.Combine(Evidence, "clips.json"), JsonSerializer.Serialize(clips));
            var outputCard = Part(monitor, "OutputCard");
            ((ComboBox)Part(outputCard, "RecordingOutputPicker")).SelectedIndex = 1;
            var codecs = (ComboBox)Part(outputCard, "VideoCodecPicker");
            codecs.SelectedItem = codecs.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Ffv1"));
            if (Part(outputCard, "AudioCodecPanel").Visibility == Visibility.Visible)
                throw new InvalidDataException("A video-only camera offered an audio encoder.");
            var audioPicker = (ComboBox)Part(card, "AudioSourcePicker");
            void SelectInput(string id) => audioPicker.SelectedItem = audioPicker.Items.Cast<object>().Single(item =>
            {
                var device = item.GetType().GetProperty("Value")?.GetValue(item);
                return (string?)device?.GetType().GetProperty("Id")?.GetValue(device) == id;
            });
            var output = (ComboBox)Part(outputCard, "RecordingOutputPicker");
            var formatClips = new List<string>();
            var skipSequences = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(fixture, "fixture_skip_sequences"));
            var metrics = Part(monitor, "Metrics");
            string? MissingFrames()
            {
                var label = Descendants(metrics).OfType<TextBlock>().FirstOrDefault(block => block.Text == "Sequence gaps (frames)");
                return (label?.Parent as StackPanel)?.Children.OfType<TextBlock>().LastOrDefault()?.Text;
            }
            foreach (var fourCc in new[] { "NV12", "NM12", "UYVY", "YU12", "YM21", "GREY", "Y16 -BE", "YVYU" })
            {
                color.SelectedItem = color.Items.Cast<object>().Single(o => Label(o) == fourCc);
                Press(preview);
                await Until(() => source.DecodedFrames >= 3 && record.IsEnabled, "live " + fourCc);
                await Until(() => MissingFrames() == "0", fourCc + " clean session");
                skipSequences(5);
                await Until(() => MissingFrames() == "5", fourCc + " preview-only gap");
                for (int profile = 0; profile < 2; profile++)
                {
                    output.SelectedIndex = profile;
                    Press(record);
                    await Until(() => source.IsRecording, fourCc + " recording");
                    long start = source.DecodedFrames;
                    await Until(() => source.DecodedFrames >= start + 2, fourCc + " first recorded interval");
                    if (fourCc == "NV12" && profile == 0) skipSequences(3);
                    if (fourCc == "NM12" && profile == 1) skipSequences(2);
                    await Until(() => source.DecodedFrames >= start + 8, fourCc + " advancing during recording");
                    string expected = fourCc == "NV12" ? "8" : fourCc == "NM12" && profile == 1 ? "7" : "5";
                    await Until(() => MissingFrames() == expected, fourCc + " visible session sequence gap count");
                    Press(record);
                    await Until(() => record.IsEnabled && !source.IsFinalizing && !source.IsRecording &&
                        source.SavedPath is { } path && File.Exists(path) && !formatClips.Contains(path), fourCc + " publication");
                    formatClips.Add(source.SavedPath!);
                    long held = source.DecodedFrames;
                    await Until(() => source.DecodedFrames >= held + 2, fourCc + " live after stop");
                }
                Press(preview);
                await Until(() => !source.IsCapturing && preview.IsEnabled, fourCc + " release");
            }
            await Until(() => checks.Completion.IsCompleted, "raw format clip QC completed");
            File.WriteAllText(Path.Combine(Evidence, "format-clips.json"), JsonSerializer.Serialize(formatClips));
            color.SelectedItem = color.Items.Cast<object>().Single(o => Label(o) == "YUYV");
            output.SelectedIndex = 0;
            SelectInput("CaptureRackUnplug.monitor");
            Press(preview);
            await Until(() => source.AudioInfo?.Channels == 2 && record.IsEnabled, "disposable PCM input ready");
            Press(record);
            await Until(() => source.IsRecording, "PCM disconnect clip opened");
            long beforeDisconnect = source.DecodedFrames;
            await Until(() => source.DecodedFrames >= beforeDisconnect + 6, "video and PCM before input removal");
            using (var unplug = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("pactl")
            {
                ArgumentList = { "unload-module", Environment.GetEnvironmentVariable("CAPTURERACK_TEST_INPUT_MODULE")! },
                UseShellExecute = false
            })!)
            {
                await unplug.WaitForExitAsync();
                if (unplug.ExitCode != 0) throw new IOException("Could not remove the isolated PCM input.");
            }
            await Until(() => !source.IsRecording && !source.IsFinalizing, "lost input closes the clip writer");
            if (source.CanRecord || record.IsEnabled || source.AudioInfo != null || source.SavedPath != null ||
                !File.Exists(source.RecordingReportPath))
                throw new InvalidDataException($"Input removal: canRecord={source.CanRecord}, button={record.IsEnabled}, audio={source.AudioInfo}, published={source.SavedPath}, report={source.RecordingReportPath}");
            long afterDisconnect = source.DecodedFrames;
            await Until(() => source.DecodedFrames >= afterDisconnect + 3, "video continues after PCM input removal");
            using (var liveReport = await CopyCameraDiagnosticsAsync((Button)Part(details, "CopyDiagnosticsButton")))
                CheckCameraReport(liveReport.RootElement.GetProperty("Preview"), "active", unreadable: false, audio: true, audioFailed: true);
            Press(preview);
            await Until(() => !source.IsCapturing && preview.IsEnabled, "release preview after input removal");
            await CheckStoppedCameraReportAsync(details, unreadable: false, audio: true, audioFailed: true);
            await CheckPcmInspectionAsync(details, sample: true, expectAudio: false);
            output.SelectedIndex = 1;
            SelectInput("CaptureRackB.monitor");
            await CheckChangedCameraAudioAsync(details, Label(audioPicker.SelectedItem!));
            await CheckPcmInspectionAsync(details, sample: false, expectAudio: true);
            await CheckPcmInspectionAsync(details, sample: true, expectAudio: true);
            await Until(() => Part(outputCard, "AudioCodecPanel").Visibility == Visibility.Visible, "selected PCM input offers audio codecs");
            var audioCodecs = (ComboBox)Part(outputCard, "AudioCodecPicker");
            audioCodecs.SelectedItem = audioCodecs.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Pcm"));
            Press(preview);
            await Until(() => source.DecodedFrames >= 3 && record.IsEnabled && source.AudioInfo?.Channels == 2, "reopened V4L2 camera with stereo input");
            using (var healthy = await CopyCameraDiagnosticsAsync((Button)Part(details, "CopyDiagnosticsButton")))
                CheckCameraReport(healthy.RootElement.GetProperty("Preview"), "active", unreadable: false, audio: true);
            output.SelectedIndex = 0;
            var pcmClips = new List<string>();
            release = HoldQc(checks);
            holdQc = true;
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    Press(record);
                    await Until(() => source.IsRecording, "camera and PCM clip start");
                    if (i == 0)
                    {
                        await CheckCameraListeningAsync(monitor);
                        if (!source.IsRecording) throw new InvalidDataException("Changing the speaker ended the camera clip.");
                    }
                    if (i == 1)
                    {
                        if (!await checks.UsesReportPathsAsync(pcmClips[0]))
                            throw new InvalidOperationException("Second PCM clip did not overlap the first clip's QC.");
                        holdQc = false;
                        release.TrySetResult();
                    }
                    long start = source.ReceivedUnits;
                    await Until(() => source.ReceivedUnits >= start + 16, "ongoing PCM recording");
                    Press(record);
                    await Until(() => record.IsEnabled && !source.IsRecording && !source.IsFinalizing &&
                        source.SavedPath is { } saved && File.Exists(saved) && !pcmClips.Contains(saved), "camera and PCM clip finalized");
                    pcmClips.Add(source.SavedPath!);
                    long held = source.DecodedFrames;
                    await Until(() => source.DecodedFrames >= held + 3 && source.AudioInfo?.Channels == 2, "live preview after PCM clip");
                }
            }
            finally { if (holdQc) release.TrySetResult(); }
            File.WriteAllText(Path.Combine(Evidence, "pcm-clips.json"), JsonSerializer.Serialize(pcmClips));
            output.SelectedIndex = 1;
            Press(record);
            await Until(() => source.IsRecording, "FFV1 clip start");
            var began = source.ReceivedUnits;
            await Until(() => source.ReceivedUnits >= began + 16 && source.IsRecording, "FFV1 clip before window close");
            File.WriteAllText(Path.Combine(Evidence, "v4l2-window.json"), JsonSerializer.Serialize(new { mode, count = devices.Items.Count, status }));
            using var close = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("wmctrl")
            {
                ArgumentList = { "-F", "-c", "CaptureRack QC" },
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
