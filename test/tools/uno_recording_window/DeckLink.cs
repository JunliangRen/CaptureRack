using CaptureRack.DeckLink;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public static partial class StartupHook
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ReadAnalog(out int video, out int audio, out int flags, out int consumer, out double left, out double right);

    private static async Task<List<string>> RecordDeckLinkPairAsync(FrameworkElement page, ILiveMediaSource input,
        Button record, Func<long> deliveries, Action<int> configure, Func<Task> receive)
    {
        var checks = RecordingQc(page);
        var release = HoldQc(checks);
        var paths = new List<string>();
        try
        {
            for (int i = 0; i < 2; i++)
            {
                configure(i);
                var card = Part(Part(page, "MonitorContent"), "OutputCard");
                var previewName = ((TextBlock)Part(card, "RecordingFilenamePreview")).Text;
                Press(record);
                await Until(() => input.IsRecording, "DeckLink recording attached");
                if (i == 1)
                {
                    if (!await checks.UsesReportPathsAsync(paths[0]))
                        throw new InvalidDataException("Previous DeckLink QC was not queued.");
                    release.TrySetResult();
                }
                await receive();
                Press(record);
                await Until(() => !input.IsRecording && !input.IsFinalizing && input.SavedPath is { } path &&
                    !paths.Contains(path) && File.Exists(path), "published DeckLink clip");
                ClipFilenameCheck.Verify(previewName, input.SavedPath!);
                paths.Add(input.SavedPath!);
                long stopped = deliveries();
                await Until(() => deliveries() >= stopped + 3 && record.IsEnabled, "continued DeckLink preview");
            }
            return paths;
        }
        finally { release.TrySetResult(); }
    }

    private static async Task CheckNamedDeckLinkAsync(FrameworkElement page, string name)
    {
        await ChooseSourceAsync(page, "DeckLink");
        await Until(() => !(bool)page.GetType().GetField("scanningDeckLink", Members)!.GetValue(page)!, "DeckLink enumeration");
        var card = (FrameworkElement)page.GetType().GetField("DeckLinkInspector", Members)!.GetValue(page)!;
        var devices = (ComboBox)Part(card, "DevicePicker");
        var matches = devices.Items.OfType<CaptureDevice>().Where(d => d.Name == name).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException($"Expected one DeckLink named '{name}', found {matches.Length}.");
        var device = matches[0];
        devices.SelectedItem = device;
        var video = (ComboBox)Part(card, "VideoInputPicker");
        var audio = (ComboBox)Part(card, "AudioInputPicker");
        var route = device.VideoSources.Single(v => v.Name == device.VideoInput);
        video.SelectedItem = video.Items.OfType<VideoInputSource>().Single(v => v.Id == route.Id);
        uint audioId = device.AudioSources.Single(a => a.Name == device.AudioInput).Id;
        audio.SelectedItem = audio.Items.OfType<AudioInputSource>().Single(a => a.Id == audioId);
        var mode = await Task.Run(() => UnixDeckLinkCapture.GetLockedVideoInputMode(device, route.Id));
        void Save(string outcome, List<string> paths) =>
            File.WriteAllText(Path.Combine(Evidence, "card.json"), JsonSerializer.Serialize(new
            {
                outcome, device.Name, device.VideoInput, device.AudioInput, mode, paths,
                selectedVideo = ((VideoInputSource)video.SelectedItem).Name,
                selectedAudio = ((AudioInputSource)audio.SelectedItem).Name
            }));
        if (!device.SupportsFormatDetection && mode == null)
        {
            Save("no-detected-mode", []);
            return;
        }
        var modes = (ComboBox)Part(card, "ModePicker");
        modes.SelectedItem = modes.Items.Cast<object>().Single(m => Equals(m.GetType().GetProperty("Id")!.GetValue(m), mode));
        var monitor = Part(page, "MonitorContent");
        ((TextBox)Part(monitor, "OutputDirectory")).Text = Evidence;
        var commands = Part(monitor, "CaptureCommands");
        var preview = (Button)Part(commands, "StartButton");
        var record = (Button)Part(commands, "RecordButton");
        var input = (ILiveMediaSource)monitor.GetType().GetField("camera", Members)!.GetValue(monitor)!;
        await Until(() => preview.IsEnabled, "named DeckLink ready");
        Press(preview);
        try
        {
            var timer = Stopwatch.StartNew();
            await Until(() => input.PreviewFailure != null ? throw new IOException(input.PreviewFailure) :
                record.IsEnabled || timer.Elapsed > TimeSpan.FromSeconds(10), "check routed input");
            if (!record.IsEnabled)
            {
                if (input.HasInput || input.ReceivedUnits <= input.DecodedFrames)
                    throw new InvalidDataException("Recording unavailable on the routed input without confirmed no-input callbacks.");
                Save("no-input", []);
                return;
            }
            var paths = await RecordDeckLinkPairAsync(page, input, record, () => input.ReceivedUnits, _ => { }, async () =>
            {
                long started = input.ReceivedUnits;
                await Until(() => input.ReceivedUnits >= started + 12, "received samples on the current input");
            });
            await Until(() => paths.All(p => File.Exists(Path.ChangeExtension(p, ".capture.json"))), "both published QC reports");
            Save("recorded", paths);
        }
        finally
        {
            if (input.IsCapturing) await input.StopForCloseAsync();
        }
    }

    private static IntPtr LoadDeckLinkFixture(string library)
    {
        var handle = NativeLibrary.Load(library);
        NativeLibrary.SetDllImportResolver(Assembly.Load("CaptureRack.DeckLink"),
            (name, _, _) => name == "CaptureRackDeckLink" ? handle : IntPtr.Zero);
        return handle;
    }

    private static async Task ExerciseDeckLinkAsync(FrameworkElement page, string library)
    {
        var handle = LoadDeckLinkFixture(library);
        var sessions = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_sessions"));
        var pairs = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_delivered_pairs"));
        var route = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_route"));
        var signal = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_signal"));
        await ChooseSourceAsync(page, "DeckLink");
        var monitor = Part(page, "MonitorContent");
        var inspector = (ContentPresenter)Part(monitor, "CameraInspector");
        await Until(() => monitor.Visibility == Visibility.Visible && inspector.Content is FrameworkElement, "DeckLink workspace");
        var card = (FrameworkElement)inspector.Content;
        var devices = (ComboBox)Part(card, "DevicePicker");
        var video = (ComboBox)Part(card, "VideoInputPicker");
        if (devices.SelectedItem is not CaptureDevice { PersistentId: 42 } ||
            video.SelectedItem is not VideoInputSource { Id: 1 } ||
            ((ComboBox)Part(card, "AudioInputPicker")).SelectedItem is not AudioInputSource { Id: 1 })
            throw new InvalidDataException("The SDK fixture did not restore its routed SDI and embedded audio inputs.");
        video.SelectedIndex = 1;
        var commands = Part(monitor, "CaptureCommands");
        var preview = (Button)Part(commands, "StartButton");
        var record = (Button)Part(commands, "RecordButton");
        ((TextBox)Part(monitor, "OutputDirectory")).Text = Evidence;
        var input = (ILiveMediaSource)monitor.GetType().GetField("camera", Members)!.GetValue(monitor)!;
        long Displayed() => (long)monitor.GetType().GetField("displayedPictures", Members)!.GetValue(monitor)!;
        var video8 = (Button)Part(card, "VideoFormat8Button");
        var video10 = (Button)Part(card, "VideoFormat10Button");
        var pcm16 = (Button)Part(card, "AudioFormat16Button");
        var pcm32 = (Button)Part(card, "AudioFormat32Button");
        Press(preview);
        await Until(() => input.PreviewFailure != null ? throw new InvalidOperationException(input.PreviewFailure) :
            Displayed() >= 3 && record.IsEnabled && input.AudioInfo?.Channels == 2, "received DeckLink picture and PCM");
        if (StudioWindowContract.FindVisible(monitor, "InspectorPanel") == null)
            Press((Button)Header(page).FindName("ToggleInspectorButton"));
        await Until(() => StudioWindowContract.FindVisible(monitor, "DevicePicker") != null, "open DeckLink inspector");
        Console.WriteLine($"DeckLink inspector notice: {((TextBlock)Part(monitor, "InspectorNoticeText")).Text}");
        await Until(() => StudioWindowContract.FindVisible(monitor, "InspectorNoticeText") is TextBlock text &&
            text.Text == "Stop preview to change the device. Input settings can be changed before recording." &&
            StudioWindowContract.FindVisible(monitor, "InspectorNoticeIcon") is FontIcon icon && icon.Glyph == "\uE946",
            "DeckLink inspector explains active capture");
        if (devices.IsEnabled || route() != 2) throw new InvalidDataException("Active DeckLink routing was not applied and locked.");
        await CheckCameraFullscreenAsync(monitor, Displayed);
        signal(0);
        await Until(() => !input.HasInput && input.ReceivedUnits > input.DecodedFrames, "DeckLink signal loss");
        signal(1);
        await Until(() => input.HasInput && record.IsEnabled, "DeckLink signal recovery");
        var outputCard = Part(monitor, "OutputCard");
        var outputPicker = (ComboBox)Part(outputCard, "RecordingOutputPicker");
        var clips = await RecordDeckLinkPairAsync(page, input, record, Displayed, index =>
        {
            if (index == 0) return;
            outputPicker.SelectedIndex = 1;
            var codecs = (ComboBox)Part(outputCard, "VideoCodecPicker");
            codecs.SelectedItem = codecs.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Ffv1"));
            ((ComboBox)Part(outputCard, "AudioCodecPicker")).SelectedIndex = 0;
        }, async () =>
        {
            if (video8.IsEnabled || video10.IsEnabled || pcm16.IsEnabled || pcm32.IsEnabled)
                throw new InvalidDataException("DeckLink depth controls remained enabled while recording.");
            int attached = pairs();
            long started = Displayed();
            await Until(() => Displayed() >= started + 8 && pairs() - attached >= 9, "DeckLink pictures while recording");
        });
        if (sessions() != 1) throw new InvalidDataException("Consecutive clips reopened the stream.");
        outputPicker.SelectedIndex = 0;
        Press(pcm32);
        if (sessions() != 1 || !input.CanRecord || !record.IsEnabled)
            throw new InvalidDataException("Selecting 32-bit recording interrupted the input.");
        Press(video10);
        await Until(() => sessions() == 2 && input.CanRecord && record.IsEnabled && Displayed() >= 3, "preview reopened at 10 bits");
        await StartClip();
        Press(record);
        await Until(() => !input.IsRecording && !input.IsFinalizing && File.Exists(input.SavedPath), "published 10-bit video and 32-bit PCM");
        var depthClip = input.SavedPath!;
        await Until(() => input.CanRecord && record.IsEnabled, "input ready after publishing 32-bit PCM");
        Press(pcm16);
        if (sessions() != 2 || !input.CanRecord) throw new InvalidDataException("Selecting 16-bit PCM reopened the stream.");
        Press(video8);
        await Until(() => sessions() == 3 && input.CanRecord && record.IsEnabled, "preview returned to 8 bits");
        File.WriteAllText(Path.Combine(Evidence, "decklink-depth.json"), JsonSerializer.Serialize(depthClip));
        Press(preview);
        await Until(() => !input.IsCapturing && devices.IsEnabled, "DeckLink closed");
        if (sessions() != 3 || route() != 1) throw new InvalidDataException("Session count or restored DeckLink route is incorrect.");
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
            // One callback may already be in flight at attachment. Count only fully subsequent pairs.
            int attached = pairs();
            await Until(() => pairs() - attached >= 6, "delivered five complete frame and PCM pairs after attachment");
        }
        await StartClip();
        Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_change_mode"))();
        await Until(() => !input.IsRecording && sessions() == 5 && record.IsEnabled && input.SavedPath != null,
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
        await Until(() => RecordingQc(page).Completion.IsCompleted, "completed DeckLink reports");
        await Until(() => preview.IsEnabled, "ready after a failed SDK read");
        Press(preview);
        await Until(() => input.CanRecord && video10.IsEnabled, "input ready to change depth");
        int beforeClose = sessions();
        Press(video10);
        await input.StopForCloseAsync();
        await Until(() => !input.IsCapturing && devices.IsEnabled, "close superseded the depth switch");
        if (sessions() != beforeClose || route() != 1) throw new InvalidDataException("Closing reopened the SDK stream.");
        Press(video8);
        Press(preview);
        await Until(() => input.CanRecord && video10.IsEnabled, "reopened manually at 8 bits");
        int beforeFailure = sessions();
        Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_fail_open"))();
        Press(video10);
        await Until(() => !input.IsCapturing && input.PreviewFailure != null && devices.IsEnabled, "failed depth switch released input");
        if (sessions() != beforeFailure || route() != 1) throw new InvalidDataException("Failed format change leaked a session or route.");
        Press(video8);
        Press(preview);
        await Until(() => sessions() == beforeFailure + 1 && input.CanRecord, "manual recovery after failed depth switch");
        Press(preview);
        await Until(() => !input.IsCapturing, "closed recovered DeckLink input");
        if (StudioWindowContract.FindVisible(monitor, "InspectorNotice") != null)
            throw new InvalidDataException("DeckLink kept the active capture hint after stop.");
        var scenario = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_vanc"));
        var mappings = Marshal.GetDelegateForFunctionPointer<RequestCount>(NativeLibrary.GetExport(handle, "fixture_mappings"));
        video.SelectedIndex = 0;
        modes.SelectedItem = modes.Items.Cast<object>().Single(item => Equals(item.GetType().GetProperty("Id")?.GetValue(item), 0x6e747363u));
        var scan = (Button)Part(card, "VancScanButton");
        var status = (TextBlock)Part(card, "VancScanStatusText");
        var fields = Enumerable.Range(1, 3).Select(i => (NumberBox)Part(card, $"VancInputLine{i}")).ToArray();
        async Task<string> Scan(int kind, int[] expected)
        {
            scenario(kind);
            if (!scan.IsEnabled) throw new InvalidDataException("Scan unavailable on idle SDI input.");
            Press(scan);
            if (preview.IsEnabled || record.IsEnabled || devices.IsEnabled || !scan.IsEnabled)
                throw new InvalidDataException("Scan did not reserve the receiver or allow cancellation.");
            await Until(() => devices.IsEnabled && preview.IsEnabled, "completed ancillary scan");
            if (!fields.Select(field => (int)field.Value).SequenceEqual(expected) || mappings() != 91011 || route() != 2)
                throw new InvalidDataException("Unexpected prefill or hardware mapping after scan: " + status.Text);
            return status.Text;
        }
        var direct = await Scan(1, [12, 21, 0]);
        var mapped = await Scan(2, [21, 0, 0]);
        if (!direct.Contains("VANC packets — 12") || direct.Contains("15") || !direct.Contains("CEA-608 data — 21") ||
            !mapped.Contains("Unidentified waveform — 18") || !mapped.Contains("CEA-608 data — 21"))
            throw new InvalidDataException(direct + Environment.NewLine + mapped);
        Press(scan);
        await Until(() => mappings() != 91011, "temporary field mapping applied");
        Press(scan);
        await Until(() => preview.IsEnabled && status.Text == "Scan cancelled.", "cancelled ancillary scan");
        if (mappings() != 91011 || route() != 2 || !devices.IsEnabled) throw new InvalidDataException("Cancelled scan retained device settings.");
        Press(scan);
        await Until(() => mappings() != 91011, "mapping active before SDK failure");
        Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_fail_mapped_read"))();
        await Until(() => preview.IsEnabled && devices.IsEnabled, "released scan after unreadable frame");
        if (mappings() != 91011 || route() != 2 || !status.Text.Contains("Video buffer read"))
            throw new InvalidDataException("Failed scan did not restore routing and report the SDK error: " + status.Text);
        File.WriteAllText(Path.Combine(Evidence, "decklink-vanc.json"), JsonSerializer.Serialize(new { direct, mapped }));
        var setMode = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_idle_mode"));
        var setRoute = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(handle, "fixture_external_route"));
        var bitrateBadge = Part(card, "BitrateBadge");
        scenario(1);
        string failedScan = status.Text;
        foreach (var depth in new[] { pcm32, pcm16 })
        {
            if (!depth.IsEnabled) throw new InvalidDataException("PCM depth unavailable after SDK failure.");
            Press(depth);
            if (status.Text != failedScan) throw new InvalidDataException("PCM depth discarded the input scan.");
        }
        Press(video10); // The NTSC fixture supplies v210 ancillary lines.
        if (status.Text.Length != 0 || ((Border)Part(card, "VancScanStatusBanner")).Visibility != Visibility.Collapsed)
            throw new InvalidDataException("New video depth retained an obsolete scan.");
        Press(preview);
        await Until(() => input.CanRecord && scan.IsEnabled, "scan available during preview");
        var beforeScan = sessions();
        Press(scan);
        var scanTimer = Stopwatch.StartNew();
        await Until(() => scanTimer.Elapsed > TimeSpan.FromSeconds(15)
            ? throw new InvalidDataException($"Scan and resume: {status.Text}, sessions {beforeScan}/{sessions()}, " +
                $"capturing {input.IsCapturing}, recordable {input.CanRecord}, error {input.PreviewFailure}")
            : sessions() > beforeScan && input.CanRecord && scan.IsEnabled && status.Text.Contains("VANC packets"),
            "scan results and resumed preview");
        Press(preview);
        await Until(() => !input.IsCapturing && devices.IsEnabled, "released preview after scanning");
        if (!status.Text.Contains("VANC packets")) throw new InvalidDataException("Stopping preview discarded the scan.");
        modes.SelectedIndex = 0;
        if (status.Text.Length != 0 || ((Border)Part(card, "VancScanStatusBanner")).Visibility != Visibility.Collapsed)
            throw new InvalidDataException("Selecting automatic mode retained the previous mode's scan.");
        Press(video8);
        var snapshotSessions = sessions();
        var surface = Part(monitor, "PreviewSurface");
        double PictureAspect() => surface.Width / surface.Height;
        uint? ObservedId()
        {
            var mode = card.GetType().GetProperty("IdleDetectedMode", Members)!.GetValue(card);
            return (uint?)mode?.GetType().GetProperty("Id")!.GetValue(mode);
        }
        setRoute(1);
        setMode(0x6e747363);
        await Until(() => ObservedId() == 0x6e747363 && bitrateBadge.Visibility == Visibility.Visible && input.HasDeinterlace,
            "NTSC lock during idle auto detection");
        var filter = (ComboBox)Part(Part(monitor, "Options"), "PreviewDeinterlacePicker");
        var settingsFilter = (ComboBox)Part(Part(page, "SettingsPage"), "SettingsDeinterlacePicker");
        filter.SelectedIndex = 1;
        StudioWindowContract.CheckDeinterlace(filter, settingsFilter, false, "BobWeave2x");
        double ntscAspect = PictureAspect();
        setMode(0x70616c70);
        await Until(() => ObservedId() == 0x70616c70 && !input.HasDeinterlace &&
            Math.Abs(PictureAspect() - ntscAspect) > 0.01, "progressive fixture aspect after a mode change");
        StudioWindowContract.CheckDeinterlace(filter, settingsFilter, true, "BobWeave2x");
        double progressiveAspect = PictureAspect();
        setMode(0);
        await Until(() => ObservedId() == null && bitrateBadge.Visibility == Visibility.Collapsed && input.HasDeinterlace &&
            Math.Abs(PictureAspect() - progressiveAspect) < 0.001, "lost idle lock, retained picture geometry");
        setMode(0x6e747363);
        await Until(() => ObservedId() == 0x6e747363, "idle input relocked");
        StudioWindowContract.CheckDeinterlace(filter, settingsFilter, false, "BobWeave2x");
        setRoute(2);
        await Until(() => ObservedId() == null && bitrateBadge.Visibility == Visibility.Collapsed, "different physical connector");
        if (sessions() != snapshotSessions || route() != 2 || !preview.IsEnabled)
            throw new InvalidDataException("Idle status polling opened streams or changed routing.");
        setMode(-1);
        var analog = Marshal.GetDelegateForFunctionPointer<ReadAnalog>(NativeLibrary.GetExport(handle, "fixture_analog"));
        (int Video, int Audio, int Flags, int Consumer, double Left, double Right) DriverSettings()
        {
            analog(out int v, out int a, out int f, out int c, out double l, out double r);
            return (v, a, f, c, l, r);
        }
        static void SelectId(ComboBox picker, uint id) => picker.SelectedItem =
            picker.Items.Cast<object>().Single(item => Equals(item.GetType().GetProperty("Id")!.GetValue(item), id));
        var audio = (ComboBox)Part(card, "AudioInputPicker");
        SelectId(video, 16);
        SelectId(audio, 16);
        SelectId(modes, 0x70616c70);
        var ire = (ComboBox)Part(card, "AnalogIrePicker");
        var component = (ComboBox)Part(card, "AnalogComponentPicker");
        var level = (ComboBox)Part(card, "AnalogAudioLevelPicker");
        var gain = (CheckBox)Part(card, "AnalogGainOverrideCheckBox");
        var left = (Slider)Part(card, "AnalogGainLeftSlider");
        var right = (Slider)Part(card, "AnalogGainRightSlider");
        ire.SelectedIndex = 2;
        level.SelectedIndex = 1;
        Press(gain);
        left.Value = 4.5;
        if (right.Value != 4.5) throw new InvalidDataException("Linked input gains diverged.");
        Press((Button)Part(card, "AnalogGainLinkButton"));
        right.Value = -3.5;
        var original = DriverSettings();
        if (original != (2, 1, 8, 1, 2.5, -1.5)) throw new InvalidDataException("Editing idle settings changed the driver.");
        Press(preview);
        await Until(() => input.CanRecord && record.IsEnabled, "analog preview started");
        if (DriverSettings() != (16, 16, 9, 0, 4.5, -3.5) || !ire.IsEnabled || !left.IsEnabled)
            throw new InvalidDataException("Analog preview did not apply the editable input settings.");
        level.SelectedIndex = 2;
        await Until(() => input.CanRecord && DriverSettings().Consumer == 1 && !left.IsEnabled, "live HiFi level");
        level.SelectedIndex = 1;
        await Until(() => input.CanRecord && DriverSettings() == (16, 16, 9, 0, 4.5, -3.5), "live professional level");
        await StartClip();
        if (ire.IsEnabled || level.IsEnabled || left.IsEnabled || video.IsEnabled || audio.IsEnabled || modes.IsEnabled)
            throw new InvalidDataException("Recording left DeckLink input controls editable.");
        Press(record);
        await Until(() => !input.IsRecording && !input.IsFinalizing && File.Exists(input.SavedPath), "published analog clip");
        string analogPath = input.SavedPath!;
        if (DriverSettings() != (16, 16, 9, 0, 4.5, -3.5))
            throw new InvalidDataException("Detaching a clip changed the active input settings.");
        Press(preview);
        await Until(() => !input.IsCapturing && devices.IsEnabled, "analog preview closed");
        if (DriverSettings() != original) throw new InvalidDataException("Analog input settings were not restored.");
        SelectId(video, 8);
        SelectId(modes, 0x70616c70);
        component.SelectedIndex = 2;
        level.SelectedIndex = 2;
        Press(preview);
        await Until(() => input.CanRecord, "component consumer input");
        if (DriverSettings() != (8, 16, 10, 1, 2.5, -1.5))
            throw new InvalidDataException("Consumer mode applied a manual gain or used the wrong component level.");
        Press(preview);
        await Until(() => !input.IsCapturing && devices.IsEnabled, "component input closed");
        if (DriverSettings() != original) throw new InvalidDataException("Component input settings were not restored.");
        Marshal.GetDelegateForFunctionPointer<FinishRequest>(NativeLibrary.GetExport(handle, "fixture_fail_open"))();
        Press(preview);
        await Until(() => input.PreviewFailure != null && !input.IsCapturing && devices.IsEnabled, "analog setup rolled back");
        if (DriverSettings() != original) throw new InvalidDataException("Failed preview retained analog settings.");
        await Until(() => File.Exists(Path.ChangeExtension(analogPath, ".capture.json")), "analog clip QC completed");
        File.WriteAllText(Path.Combine(Evidence, "decklink-analog.json"), JsonSerializer.Serialize(analogPath));
        await ChooseSourceAsync(page, "TestSignal");
        File.WriteAllText(Path.Combine(Evidence, "decklink-window.json"), JsonSerializer.Serialize(clips));
    }
}
