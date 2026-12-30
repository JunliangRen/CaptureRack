using System.Runtime.InteropServices;
using System.Text.Json;
using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public static partial class StartupHook
{
    private static async Task CheckPacketInspectionAsync(FrameworkElement card, ILiveMediaSource source, string size, string encoding, bool opaque = false)
    {
        var details = Part(card, "FormatDetails");
        if (source.CanStart || source.CanRecord || Part(card, "PreviewUnavailableBanner").Visibility != Visibility.Visible ||
            ((TextBlock)Part(card, "PreviewUnavailable")).Text != "Live preview is unavailable for this format. You can still test sample delivery." ||
            !((Button)Part(details, "SampleButton")).IsEnabled || !((Button)Part(details, "NegotiateButton")).IsEnabled)
            throw new InvalidDataException("A diagnostic-only camera mode must allow packet inspection.");

        await CheckIdleCameraDetailsAsync(details, size, opaque);
        using var report = await CopyCameraDiagnosticsAsync((Button)Part(details, "CopyDiagnosticsButton"));
        var sample = report.RootElement.GetProperty("Sample");
        if (source.CanStart || source.CanRecord || sample.GetProperty("Negotiated").GetProperty("Encoding").GetString() != encoding ||
            sample.GetProperty("Sample").GetProperty("Bytes").GetInt32() != (opaque ? 13 : 6) ||
            ((TextBlock)Part(details, "SampleText")).Text.Contains("Frame completeness unknown") != opaque)
            throw new InvalidDataException("Packet inspection must report the native camera payload size and keep capture disabled.");
    }

    private static async Task CheckRecordOnlyCameraAsync(FrameworkElement page, FrameworkElement monitor, FrameworkElement card,
        ILiveMediaSource source, string size)
    {
        var details = Part(card, "FormatDetails");
        var commands = (FrameworkElement)monitor.GetType().GetProperty("CaptureCommands", Members)!.GetValue(monitor)!;
        var start = (Button)commands.FindName("StartButton");
        var record = (Button)commands.FindName("RecordButton");
        if (source.HasPreview || !source.CanStart || source.CanRecord || !source.SupportsRecording ||
            Part(card, "PreviewUnavailableBanner").Visibility != Visibility.Visible ||
            ((TextBlock)Part(card, "PreviewUnavailable")).Text != "Recording is available. No picture preview.")
            throw new InvalidDataException("The idle MPEG-2 profile did not advertise capture without picture preview.");
        await CheckIdleCameraDetailsAsync(details, size);
        void CheckIdleCounters()
        {
            var metrics = source.BuildLiveTelemetry(3, key => key, System.Globalization.CultureInfo.InvariantCulture);
            if (!metrics.Select(m => m.Id).SequenceEqual(new[] { "ds-received", "ds-decoded", "ds-skipped", "ds-record-rejected" }) ||
                metrics.Any(m => m.Value != "—"))
                throw new InvalidDataException("An idle camera displayed live statistics.");
        }
        CheckIdleCounters();
        var output = (TextBox)Part(monitor, "OutputDirectory");
        string previous = output.Text;
        output.Text = Path.Combine(Evidence, "mpeg2");
        Press(start);
        await Until(() => source.IsCapturing && record.IsEnabled, "MPEG-2 input delivering packets");
        var outputCard = Part(monitor, "OutputCard");
        var profile = (ComboBox)Part(outputCard, "RecordingOutputPicker");
        var codecs = (ComboBox)Part(outputCard, "VideoCodecPicker");
        var clips = new List<string>();
        for (int i = 0; i < 3; ++i)
        {
            profile.SelectedIndex = i == 2 ? 1 : 0;
            if (i == 2) codecs.SelectedItem = codecs.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Ffv1"));
            var template = ((TextBlock)Part(outputCard, "RecordingFilenamePreview")).Text;
            Press(record);
            await Until(() => source.IsRecording, "MPEG-2 recording");
            if (source.SavedPath != null || source.RecordingReportPath != null)
                throw new InvalidDataException("Starting a camera recording retained the previous result.");
            bool directCopy = source.RecordingDetail?.StartsWith("Recording native samples", StringComparison.Ordinal) == true;
            if (directCopy != (i < 2) || directCopy && source.RecordingDetail?.Contains(output.Text, StringComparison.Ordinal) != true)
                throw new InvalidDataException("Wrong capture mode or destination: " + source.RecordingDetail);
            long before = source.ReceivedUnits;
            await Until(() => source.ReceivedUnits >= before + 8, "MPEG-2 packets during recording");
            if (source.DecodedFrames != 0 || source.HasPreview || source.PreviewHint != "DsMpeg2RecordOnly")
                throw new InvalidDataException("Compressed packets entered the picture decoder.");
            var metrics = source.BuildLiveTelemetry(3, key => key, System.Globalization.CultureInfo.InvariantCulture);
            if (metrics.Single(m => m.Id == "ds-received").Value is "0" or "—" ||
                metrics.Single(m => m.Id == "ds-decoded").Value != "0" ||
                metrics.Single(m => m.Id == "ds-skipped").Value != "3" ||
                metrics.Single(m => m.Id == "ds-record-rejected").Value != "0")
                throw new InvalidDataException("Capture-only camera telemetry mixed input, preview and writer counters.");
            var copy = (Button)Part(details, "CopyDiagnosticsButton");
            var progress = new List<string>();
            bool earlyCopy = false;
            void Observe(object? sender, EventArgs args)
            {
                if (source.IsFinalizing && copy.IsEnabled) earlyCopy = true;
                if (source.IsFinalizing && source.RecordingDetail is { } detail &&
                    progress.LastOrDefault() != detail) progress.Add(detail);
            }
            source.StateChanged += Observe;
            try
            {
                Press(record);
                await Until(() => record.IsEnabled && !source.IsFinalizing && source.SavedPath is { } path &&
                    File.Exists(path) && !clips.Contains(path), "MPEG-2 file publication");
            }
            finally { source.StateChanged -= Observe; }
            File.WriteAllText(Path.Combine(Evidence, $"mpeg2-progress-{i}.json"), JsonSerializer.Serialize(progress));
            if (earlyCopy || !copy.IsEnabled)
                throw new InvalidDataException("Camera diagnostics must unlock only after publication.");
            if (progress.FirstOrDefault() != "Finalizing recording…")
                throw new InvalidDataException("Missing camera finalization notice.");
            ClipFilenameCheck.Verify(template, source.SavedPath!);
            if (source.RecordingDetail != $"Recording saved · {source.SavedPath}" ||
                source.RecordingReportPath != source.SavedPath + (i == 2 ? ".encoding.json" : ".recording.json"))
                throw new InvalidDataException($"Unexpected camera result: {source.RecordingDetail} / {source.RecordingReportPath}");
            await CheckCameraReportButtonAsync(card, source.RecordingReportPath!);
            clips.Add(source.SavedPath!);
        }
        Press(start);
        await Until(() => !source.IsCapturing && start.IsEnabled, "MPEG-2 input released");
        CheckIdleCounters();
        await Until(() => RecordingQc(page).Completion.IsCompleted, "MPEG-2 background QC");
        File.WriteAllText(Path.Combine(Evidence, "mpeg2-clips.json"), JsonSerializer.Serialize(clips));
        profile.SelectedIndex = 0;
        output.Text = previous;
    }

    private static async Task<string> CheckCameraFolderAsync(FrameworkElement monitor, ILiveMediaSource source, Button record)
    {
        var output = (TextBox)Part(monitor, "OutputDirectory");
        string occupied = Path.Combine(Evidence, "occupied.txt");
        File.WriteAllText(occupied, "retain");
        output.Text = occupied;
        Press(record);
        await Until(() => !source.IsRecording && source.RecordingDetail != null, "occupied camera output");
        if (source.RecordingDetail?.StartsWith("Recording failed · ", StringComparison.Ordinal) != true ||
            !source.IsCapturing || File.ReadAllText(occupied) != "retain")
            throw new InvalidDataException("A failed recording disturbed preview or the existing file.");
        string folder = Path.Combine(Evidence, "new camera folder", "clips");
        output.Text = folder;
        if (Directory.Exists(folder)) throw new InvalidDataException("Editing the camera path created it.");
        return folder;
    }

    private static async Task CheckCameraReportButtonAsync(FrameworkElement card, string path)
    {
        var button = (Button)Part(card, "OpenRecordingReportButton");
        await Until(() => button.Visibility == Visibility.Visible && button.IsEnabled, "open published camera report");
        var launcher = card.GetType().GetProperty("OpenRecordingReport", Members)!;
        var original = launcher.GetValue(card);
        var opened = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Func<string, Task<bool>> inspect = file =>
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(file));
                opened.SetResult(file);
                return Task.FromResult(true);
            };
            launcher.SetValue(card, inspect);
            Press(button);
            if (await opened.Task.WaitAsync(TimeSpan.FromSeconds(5)) != path)
                throw new InvalidDataException("The camera report button opened a different clip.");
        }
        finally { launcher.SetValue(card, original); }
    }

    private static async Task StartWithUnreadableCameraFramesAsync(FrameworkElement monitor, ILiveMediaSource input,
        Button preview, IntPtr fixture)
    {
        var setPicture = Marshal.GetDelegateForFunctionPointer<SetCatalog>(NativeLibrary.GetExport(fixture, "fixture_picture_state"));
        setPicture(3);
        try
        {
            Press(preview);
            await Until(() => !input.IsCapturing && preview.IsEnabled && input.PreviewFailure != null, "camera failed before the first sample");
            var inspector = (FrameworkElement)((ContentPresenter)Part(monitor, "CameraInspector")).Content;
            var details = Part(inspector, "FormatDetails");
            using var report = await CopyCameraDiagnosticsAsync((Button)Part(details, "CopyDiagnosticsButton"));
            var failed = report.RootElement.GetProperty("Preview");
            if (failed.GetProperty("State").GetString() != "error" ||
                string.IsNullOrWhiteSpace(failed.GetProperty("Failure").GetString()) ||
                failed.GetProperty("ReceivedFrames").GetInt64() != 0 || failed.GetProperty("DecodedFrames").GetInt64() != 0 ||
                failed.GetProperty("UnreadableFrames").GetInt64() != 0 || failed.GetProperty("FirstSample").ValueKind != JsonValueKind.Null ||
                failed.GetProperty("NegotiatedAudio").ValueKind != JsonValueKind.Null)
                throw new InvalidDataException("Camera failure retained the previous session: " + failed);
            setPicture(1);
            Press(preview);
            await CheckWaitingCameraAsync(monitor, input);
            setPicture(2);
            await CheckWaitingCameraAsync(monitor, input, unreadable: true);
        }
        finally { setPicture(0); }
        await Until(() => input.DecodedFrames > 0 && Part(monitor, "IdlePreview").Visibility == Visibility.Collapsed,
            "unreadable camera recovers on the same stream");
    }

    private static async Task CheckWaitingCameraAsync(FrameworkElement monitor, ILiveMediaSource source,
        bool unreadable = false)
    {
        var placeholder = Part(monitor, "IdlePreview");
        var title = (TextBlock)Part(placeholder, "PreviewPlaceholderText");
        var expected = unreadable ? "The device is sending frames that could not be decoded." : "Waiting for video frames";
        await Until(() => source.IsCapturing && title.Text == expected, expected);
        if (source.DecodedFrames != 0 || unreadable != (source.ReceivedUnits > 0))
            throw new InvalidDataException($"Unexpected first-frame counters {source.ReceivedUnits}/{source.DecodedFrames}.");
        StudioWindowContract.CheckPlaceholder(placeholder, true, true, expected, "");
    }

    private static async Task ExerciseFireWireAsync(FrameworkElement page)
    {
        string cameraSource = OperatingSystem.IsLinux() ? "V4L2" : OperatingSystem.IsMacOS() ? "AvFoundation" : "DirectShow";
        await ChooseSourceAsync(page, cameraSource);
        await ChooseSourceAsync(page, "FireWire");
        var workspace = (UserControl)page.FindName("MonitorContent");
        var view = (FrameworkElement)((ContentPresenter)Part(workspace, "CameraInspector")).Content;
        var card = Part(workspace, "OutputCard");
        ((TextBox)Part(workspace, "OutputDirectory")).Text = Evidence;
        ((TextBox)Part(card, "RecordingLabelBox")).Text = "FireWireTest";
        var record = (Button)Part(Part(workspace, "CaptureCommands"), "RecordButton");
        long Displayed() => (long)workspace.GetType().GetField("displayedPictures", Members)!.GetValue(workspace)!;
        var device = Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_FIREWIRE_ID");
        void SaveInspector(string id, string path)
        {
            string Read(string name) => ((TextBlock)Part(view, name)).Text;
            File.WriteAllText(path + ".inspector.json", JsonSerializer.Serialize(new
            {
                id, displayed = Displayed(), device = Read("DeviceDetails"), format = Read("FormatBadgeText"),
                status = Read("InfoSummary"), statistics = Read("StatsDetails"), raw = Read("RawDetails")
            }));
        }
        await FireWireWindowContract.Run(Evidence, (CaptureRack.Monitoring.Session.ILiveMediaSource)view, (ComboBox)Part(view, "DevicePicker"),
            Part(card, "RecordingEncodingPanel"), Part(workspace, "PictureHud"), () => Press((Button)Part(workspace, "PreviewButton")),
            () => Press(record), () => record.IsEnabled, Until, Displayed, device, SaveInspector);
        await ChooseSourceAsync(page, cameraSource);
        if (Part(card, "RecordingEncodingPanel").Visibility != Visibility.Visible)
            throw new InvalidDataException("Camera encoding choices did not return after leaving FireWire.");
        var files = JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(Evidence, "firewire-window.json")))!;
        if (!files.All(file => Path.GetFileName(file).Contains("FireWireTest", StringComparison.Ordinal)))
            throw new InvalidDataException("FireWire label missing from published path.");
        await RecordingQc(page).Completion;
        foreach (var file in files)
        {
            string? ClipReport()
            {
                var entry = ClipEntries(page).SingleOrDefault(row => Equals(row.GetType().GetProperty("FilePath")?.GetValue(row), file));
                if (entry == null) return null;
                if (entry.GetType().GetProperty("DvReport")?.GetValue(entry) is DvFileReport dv) return dv.ToJson();
                return (entry.GetType().GetProperty("TsReport")?.GetValue(entry) as TsFileReport)?.ToJson();
            }
            string? report = null;
            await Until(() => (report = ClipReport()) != null, "QC report for " + Path.GetFileName(file));
            File.WriteAllText(file + ".window-qc.json", report!);
        }
    }

    private static async Task ExerciseCameraAsync(FrameworkElement page, string name)
    {
        await ChooseSourceAsync(page, "DirectShow");
        var workspace = (UserControl)page.FindName("MonitorContent");
        var view = (FrameworkElement)((ContentPresenter)Part(workspace, "CameraInspector")).Content;
        var input = (ILiveMediaSource)view;
        var devices = (ComboBox)Part(view, "DevicePicker");
        object? Device() => devices.Items.Cast<object>().SingleOrDefault(item =>
            Equals(item.GetType().GetProperty("Name")?.GetValue(item), name));
        await Until(() => devices.IsEnabled && Device() != null, "discover requested camera");
        devices.SelectedItem = Device();
        await Until(() => input.CanStart && devices.IsEnabled, "probe requested camera");
        var output = (TextBox)Part(workspace, "OutputDirectory");
        output.Text = Evidence;
        var preview = (Button)Part(workspace, "PreviewButton");
        var record = (Button)Part(Part(workspace, "CaptureCommands"), "RecordButton");
        Press(preview);
        long Displayed() => (long)workspace.GetType().GetField("displayedPictures", Members)!.GetValue(workspace)!;
        await Until(() => Displayed() >= 5 && record.IsEnabled, "camera picture and record readiness");
        var outputCard = Part(workspace, "OutputCard");
        var encoder = (ComboBox)Part(outputCard, "RecordingOutputPicker");
        encoder.SelectedIndex = 1;
        bool visibleAudio = Part(outputCard, "AudioCodecPanel").Visibility == Visibility.Visible;
        if (visibleAudio != input.HasAudio) throw new InvalidDataException("Recording audio choice differs from the selected source tracks.");
        encoder.SelectedIndex = 0;
        var clips = new List<string>();
        for (int clip = 0; clip < 2; clip++)
        {
            Press(record);
            await Until(() => input.IsRecording && record.IsEnabled, "camera recording start");
            long start = Displayed();
            await Until(() => Displayed() >= start + 12, "advancing camera picture during recording");
            Press(record);
            await Until(() => !input.IsRecording && !input.IsFinalizing &&
                input.SavedPath is { } saved && File.Exists(saved) && !clips.Contains(saved), "published camera recording");
            clips.Add(input.SavedPath!);
            start = Displayed();
            await Until(() => Displayed() >= start + 3 && record.IsEnabled, "camera preview continued after stop");
        }
        long shown = Displayed();
        Press(preview);
        await Until(() => !input.IsCapturing && preview.IsEnabled, "camera released");
        await ChooseSourceAsync(page, "TestSignal");
        if (((ContentPresenter)Part(workspace, "CameraInspector")).Visibility != Visibility.Collapsed)
            throw new InvalidDataException("The previous camera inspector remained visible.");
        await ChooseSourceAsync(page, "DirectShow");
        var reopened = (FrameworkElement)((ContentPresenter)Part(workspace, "CameraInspector")).Content;
        var second = (ILiveMediaSource)reopened;
        var restored = (ComboBox)Part(reopened, "DevicePicker");
        await Until(() => second.CanStart && Equals(restored.SelectedItem?.GetType().GetProperty("Name")?.GetValue(restored.SelectedItem), name),
            "reopen selected camera");
        Press(preview);
        await Until(() => Displayed() >= 3 && record.IsEnabled, "reopened camera picture");
        Press(record);
        await Until(() => second.IsRecording, "third recording started");
        long beforeClose = Displayed();
        await Until(() => Displayed() >= beforeClose + 15, "third clip before closing window");
        File.WriteAllText(Path.Combine(Evidence, "camera-window.json"), JsonSerializer.Serialize(new { clips, shown }));
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        if (!process.CloseMainWindow()) throw new InvalidOperationException("Could not send a window-close request.");
        await Until(() => !second.IsCapturing && !second.IsFinalizing, "drain camera while closing");
    }
}
