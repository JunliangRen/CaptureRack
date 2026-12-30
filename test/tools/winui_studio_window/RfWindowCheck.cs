using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Windows.Foundation;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    private static partial int PostWindowMessage(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "GetFocus")]
    private static partial nint FocusedWindow();

    [LibraryImport("user32.dll", EntryPoint = "GetAncestor")]
    private static partial nint WindowAncestor(nint window, uint flags);

    private static void SendRfKey(Window owner, int key, int scan)
    {
        nint window = FocusedWindow();
        if (window == 0 || WindowAncestor(window, 2) != WinRT.Interop.WindowNative.GetWindowHandle(owner))
            throw new InvalidOperationException("The focused HWND does not belong to the RF fixture.");
        int down = 1 | (scan << 16) | (1 << 24);
        if (PostWindowMessage(window, 0x0100, (nuint)key, down) == 0 ||
            PostWindowMessage(window, 0x0101, (nuint)key, down | unchecked((int)0xc0000000)) == 0)
            throw new InvalidOperationException("Could not deliver the key to the focused RF window.");
    }

    private async Task CheckRfSliderKeysAsync(string evidence, Func<Func<bool>, string, Task> until)
    {
        string path = Path.Combine(evidence, "keys_0.001msps.s16");
        File.WriteAllBytes(path, new byte[80_000]); // 40 seconds at 1 kHz
        await OpenRfPlaybackPathAsync(path);
        if (!RfSeek.Focus(FocusState.Keyboard))
            throw new InvalidOperationException("The RF slider could not take keyboard focus.");
        var positions = new List<long>();
        int released = 0;
        var keyUp = new Microsoft.UI.Xaml.Input.KeyEventHandler((_, args) => released = (int)args.Key);
        RfSeek.AddHandler(UIElement.KeyUpEvent, keyUp, true);
        foreach (var (key, scan) in new[] { (0x27, 0x4d), (0x21, 0x49), (0x23, 0x4f), (0x24, 0x47) })
        {
            released = 0;
            SendRfKey(this, key, scan);
            await until(() => released == key, $"RF slider released key {key:X2}");
            positions.Add(playbackPosition);
        }
        RfSeek.RemoveHandler(UIElement.KeyUpEvent, keyUp);
        File.WriteAllText(Path.Combine(evidence, "rf-slider-keys.json"), JsonSerializer.Serialize(positions));
    }

    // Post the same cancellable close request as the title-bar button.
    private void RequestFixtureClose() =>
        PostWindowMessage(WinRT.Interop.WindowNative.GetWindowHandle(this), 0x0010, 0, 0);

    private async Task CheckRfTuningRequestsAsync(string evidence)
    {
        var inspector = new Views.RfInspectorView();
        var panel = (Studio.StudioRfInspector)inspector.FindName("RfPanel");
        var deviceBox = panel.SourceCard.DeviceBox;
        var tuning = panel.CaptureTuningCard;
        var selectors = (FrameworkElement)inspector.PreviewOptions.FindName("Selectors");
        var family = (ComboBox)selectors.FindName("PreviewTypeBox");
        tuning.BindChoices(false, new RfSettings(), L);
        var modern = new SignalCapture.RfDeviceChoice("modern", "Domesday", new("port", "3.2", 0x1209, 0x2347, null), null, false);
        var legacy = modern with { Ddd = modern.Ddd! with { VendorId = 0x1d50 } };
        var rtl = new SignalCapture.RfDeviceChoice("rtl", "RTL", null, new(0, "RTL", null, null, null), false);
        deviceBox.ItemsSource = new[] { modern, legacy, rtl };
        foreach (var device in new[] { modern, legacy })
        {
            deviceBox.SelectedItem = device;
            tuning.DddRate.SelectedIndex = 2;
            tuning.Format.SelectedIndex = 2;
            tuning.TestRamp.IsChecked = true;
            int hardware = device == modern ? 20 : 40;
            if (!family.IsEnabled) throw new InvalidDataException("Idle Domesday decoder disabled.");
            if (inspector.Selection is not { TestRamp: true, Format: SignalCapture.RfFileFormat.Ldf, Rate: 10_000_000 } adc ||
                adc.Ddd != device.Ddd || adc.HardwareRate != hardware * 1_000_000 || adc.SoftwareDecimation != hardware / 10)
                throw new InvalidDataException("Native Domesday recording request did not match its rate and format selectors.");
        }
        deviceBox.SelectedItem = rtl;
        if (family.IsEnabled) throw new InvalidDataException("Idle RTL incorrectly offers a video decoder.");
        foreach (int mode in new[] { 0, 1 })
        foreach (int format in new[] { 0, 1 })
        {
            tuning.RtlMode.SelectedIndex = mode;
            tuning.Format.SelectedIndex = format;
            if (!inspector.Ready || inspector.Selection is not { TestRamp: false } request ||
                request.Rtl != rtl.Rtl || request.RealRf != (mode == 0) || request.Flac != (format == 0))
                throw new InvalidDataException("Native RTL request did not match its mode and format selectors.");
        }
        tuning.FrequencyPreset.SelectedIndex = 2;
        tuning.RtlMode.SelectedIndex = 0;
        if (inspector.Ready || inspector.Selection?.Frequency != 100_000_000) throw new InvalidDataException("Invalid Hi-Fi tuning was accepted.");
        tuning.RtlMode.SelectedIndex = 1;
        if (!inspector.Ready) throw new InvalidDataException("Valid I/Q tuning was blocked.");
        var states = new List<object>();
        void CheckFields(bool editing, bool vga, bool custom, string error)
        {
            var fields = new Control[] { tuning.Format, tuning.RtlMode, tuning.FrequencyPreset, tuning.RatePreset,
                tuning.Frequency, tuning.CustomRate, tuning.TestRamp, tuning.Sw401, tuning.DddRate };
            if (fields.Any(control => control.IsEnabled != editing) || tuning.VgaControl.Slider.IsEnabled != vga ||
                (tuning.Frequency.Visibility == Visibility.Visible) != custom ||
                (tuning.CustomRate.Visibility == Visibility.Visible) != custom ||
                (tuning.RtlErrorBanner.Visibility == Visibility.Visible) != (error.Length != 0) ||
                tuning.RtlSettingHint.Text != error || tuning.LdfFormat.IsEnabled || tuning.LdfFormat.Visibility == Visibility.Visible)
                throw new InvalidDataException("Native tuning fields, gain availability or validation changed.");
            states.Add(new { editing, vga, custom, error, inspector.Ready, tuning.Selection });
        }
        CheckFields(true, false, false, "");
        tuning.RtlMode.SelectedIndex = 0;
        CheckFields(true, false, false, "RtlUseIq");
        tuning.FrequencyPreset.SelectedIndex = tuning.FrequencyPreset.Items.Count - 1;
        tuning.RatePreset.SelectedIndex = tuning.RatePreset.Items.Count - 1;
        tuning.CustomRate.Value = 900000;
        CheckFields(true, false, true, "RtlInvalidTuning");
        tuning.CustomRate.Value = 1024000;
        tuning.Frequency.Value = 1600001;
        CheckFields(true, false, true, "");
        var manual = rtl with { Vga = true };
        deviceBox.ItemsSource = new[] { manual };
        deviceBox.SelectedItem = manual;
        inspector.SetRecording(true);
        CheckFields(false, true, true, "");
        tuning.VgaControl.Slider.Value = 4;
        if (inspector.VgaReader()() != 4) throw new InvalidDataException("Live VGA edit was lost.");
        inspector.SetRecording(false);
        tuning.RatePreset.SelectedIndex = 1;
        tuning.FrequencyPreset.SelectedIndex = 0;
        CheckFields(true, true, false, "");
        File.WriteAllText(Path.Combine(evidence, "rf-tuning.json"), JsonSerializer.Serialize(states));
        bool CanCopy() => panel.SourceCard.CopyDiagnosticsButton.Visibility == Visibility.Visible;
        bool receiverOnly = CanCopy();
        inspector.SetTelemetry("FIFO", 5);
        if (!CanCopy()) throw new InvalidDataException("Missing copy action with telemetry.");
        inspector.SetTelemetry("");
        if (CanCopy() != receiverOnly) throw new InvalidDataException("Stale copy action after telemetry cleared.");
        var playback = new SignalCapture.RfDeviceChoice("file", "Playback", null, null, false, true);
        deviceBox.ItemsSource = new[] { manual, modern, playback };
        deviceBox.SelectedItem = playback;
        if (CanCopy()) throw new InvalidDataException("File-only source has a device diagnostic action.");
        deviceBox.SelectedItem = modern;
        if (CanCopy() != receiverOnly) throw new InvalidDataException("Different copy policy for Domesday and RTL.");
        File.WriteAllText(Path.Combine(evidence, "rf-copy.json"), JsonSerializer.Serialize(new { receiverOnly }));
        if (Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_IQ_FIXTURE") == "1")
        {
            var driverDevice = rtl with { Rtl = SignalCapture.RtlSdrProbe.List().Single() };
            deviceBox.ItemsSource = new[] { driverDevice };
            deviceBox.SelectedItem = driverDevice;
            tuning.RtlMode.SelectedIndex = 1;
            tuning.FrequencyPreset.SelectedIndex = 0;
            tuning.Format.SelectedIndex = 0;
            var capture = inspector.Selection!;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await Task.Run(() => capture.Run(Path.Combine(evidence, "native"), "ffmpeg", () => null,
                reading => { if (reading.Frames >= 262144) stop.Cancel(); }, stop.Token));
        }
    }

    private async Task CheckRampHistoryAsync(string evidence, ListView list, TextBlock details, Func<Func<bool>, string, Task> until)
    {
        // Replace only the device read. Exercise the window's own session, raw writer, verifier and QC view.
        var source = typeof(SignalCapture.RfCaptureSession).GetField("read",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var original = source.GetValue(rfSession);
        var words = Enumerable.Range(0, 1021).Select(i => (short)((i - 512) << 6)).ToArray();
        var block = MemoryMarshal.AsBytes(words.AsSpan()).ToArray();
        void Read(Action<byte[], int> send, CancellationToken token)
        {
            while (!token.WaitHandle.WaitOne(10)) send(block, block.Length);
        }
        var request = new SignalCapture.RfRecording(new("test", "ADC", 1, 2, null), null, false, 0,
            false, SignalCapture.RfFileFormat.Raw, TestRamp: true);
        string prefix = Path.Combine(evidence, "window-ramp");
        string path = prefix + request.Suffix;
        var measured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetValue(rfSession, (Action<Action<byte[], int>, CancellationToken>)Read);
        var preview = rfSession.StartPreviewAsync(request, token => rfSession.ReadReceiverAsync(() => null, _ => { }, token));
        try
        {
            var recording = rfSession.RecordAsync(false, request, prefix, null, () => null, _ => measured.TrySetResult());
            try { await until(() => measured.Task.IsCompleted || recording.IsCompleted, "ramp writer ready"); }
            finally { rfSession.StopRecording(); }
            await recording;
        }
        finally
        {
            source.SetValue(rfSession, original);
            rfSession.StopPreview();
            await preview;
        }
        await until(() => qcHistory.Entries.Any(e => e.FilePath == path && e.TitleKey == "QcPassed"), "ramp QC passed");
        var row = qcHistory.Entries.Single(e => e.FilePath == path);
        list.SelectedIndex = qcHistory.Entries.ToList().IndexOf(row);
        await until(() => QcCenterPage.DisplayedEntry?.Id == row.Id, "select ramp details");
        var button = (Button)QcCenterPage.FindName("RfRampFifoReportButton");
        bool hasDetails = details.Visibility == Visibility.Visible;
        if (row.Kind != QcEntryKind.RfRamp || row.RfSampleCount != new FileInfo(path).Length / 2 ||
            button.Visibility != Visibility.Visible || !Equals(button.Content, L("RfOpenFifoReport")) ||
            row.ReportFiles.ResolveArtifact((string)button.Tag) != path + ".fifo.json" ||
            hasDetails && (!details.Text.Contains(path + ".fifo.json") || !details.Text.Contains("VerifiedFileSamples")))
            throw new InvalidDataException("Incorrect ramp result, detail text or FIFO action.");
        File.WriteAllText(Path.Combine(evidence, "ramp-details.json"), JsonSerializer.Serialize(new { hasDetails }));
    }

    private async Task CheckOrdinaryRfHistoryAsync(string evidence, bool expectHistory,
        Action<Button> press, Func<Func<bool>, string, Task> until)
    {
        var panel = (Studio.StudioRfInspector)rfInspector.FindName("RfPanel");
        var choices = panel.SourceCard.DeviceBox;
        var file = choices.SelectedItem;
        var originalFolder = OutputPath.Text;
        var create = Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_RF_CREATE_FOLDER") == "1";
        var folder = Path.Combine(evidence, "receiver");
        if (!create) Directory.CreateDirectory(folder);
        OutputPath.Text = folder;
        choices.SelectedItem = choices.Items.Cast<SignalCapture.RfDeviceChoice>().Single(device => device.Rtl != null);
        var tuning = panel.CaptureTuningCard;
        tuning.RtlMode.SelectedIndex = 1;
        tuning.Format.SelectedIndex = 0;
        var paths = new List<string>();
        for (int i = 0; i < 2; i++)
        {
            if (i == 1)
            {
                press(StartButton);
                await until(() => rfSession.PreviewActive && displayedRfMeasurement?.Frames > 0, "RTL receiver preview");
            }
            if (create)
            {
                OutputPath.Text = Path.Combine(folder, $"take-{i}", "clips");
#if STUDIO_STORAGE_MONITOR
                await until(() => CurrentStorage.Reading.Folder == OutputPath.Text && CurrentStorage.Reading.Volume.HasValue,
                    "capacity before creating RF folder");
#else
                await until(() => checkedFolder == OutputPath.Text && diskSpace.HasValue, "capacity before creating RF folder");
#endif
                if (Directory.Exists(OutputPath.Text)) throw new InvalidDataException("Folder created before recording.");
            }
            await until(() => RecordButton.IsEnabled, "record command ready");
            var expectedFilename = RecordingFilenamePreview.Text;
            press(RecordButton);
            await until(() => rfWriterActive && RecordButton.IsEnabled, "RTL writer received samples");
            var path = RfFile.Text;
            ClipFilenameCheck.Verify(expectedFilename, path, rf: true);
            if (Path.GetDirectoryName(path) != OutputPath.Text) throw new InvalidDataException("Unexpected RF output path.");
            press(RecordButton);
            await until(() => !rfSession.RecordingActive && !rfWriterActive && File.Exists(path + ".json"), "RTL clip saved");
            if (expectHistory)
            {
                await until(() => qcHistory.Entries.Any(e => e.FilePath == path && e.RfReport?.WrittenSamples > 0), "RF report in QC history");
                var entry = qcHistory.Entries.Single(e => e.FilePath == path);
                using var sidecar = JsonDocument.Parse(File.ReadAllBytes(path + ".json"));
                if (entry.RfReport!.WrittenSamples != sidecar.RootElement.GetProperty("WrittenIqPairs").GetInt64() ||
                    entry.RfReport.InputSamples != sidecar.RootElement.GetProperty("ReceivedIqPairs").GetInt64())
                    throw new InvalidDataException("QC history differs from the RTL recording report.");
            }
            else if (qcHistory.Entries.Any(e => e.FilePath == path))
                throw new InvalidDataException("Baseline unexpectedly published regular RF history.");
            paths.Add(path);
        }
        if (paths.Distinct().Count() != 2 || !rfSession.PreviewActive)
            throw new InvalidDataException("Consecutive RTL recordings did not retain preview.");
        press(StartButton);
        await until(() => !rfSession.PreviewActive, "receiver released");
        if (expectHistory)
        {
            press((Button)StudioWindowContract.FindVisible(RootShell, "QcModeButton")!);
            await until(() => QcCenterPage.Visibility == Visibility.Visible, "open RF history");
            var list = (ListView)QcCenterPage.FindName("QcHistoryList");
            var details = (TextBlock)QcCenterPage.FindName("RfRecordingDetails");
            if (list.Items.Count != 2) throw new InvalidDataException("Expected two RF history rows.");
            var inspected = new HashSet<string>();
            for (int index = 0; index < list.Items.Count; index++)
            {
                list.SelectedIndex = index;
                await until(() => QcCenterPage.DisplayedEntry is { RfReport: not null } selected &&
                    details.Visibility == Visibility.Visible && details.Text.Contains(selected.FilePath + ".json") &&
                    selected.Id == qcHistory.Entries[index].Id, "selected RF sidecar in QC detail view");
                if (Environment.GetEnvironmentVariable("CAPTURERACK_RF_REPORT_ACTION") is { } expected)
                {
                    var button = (Button)QcCenterPage.FindName("RfRampFifoReportButton");
                    var row = QcCenterPage.DisplayedEntry!;
                    if ((button.Visibility == Visibility.Visible) != (expected == "1") ||
                        expected == "1" && (row.ReportFiles.ResolveArtifact((string)button.Tag) != row.FilePath + ".json" ||
                            !Equals(button.Content, L("DsOpenRecordingReport"))))
                        throw new InvalidDataException("RTL report action did not follow the selected row.");
                }
                inspected.Add(QcCenterPage.DisplayedEntry!.FilePath);
            }
            if (!inspected.SetEquals(paths)) throw new InvalidDataException("QC details did not follow the selected clip.");
            if (Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_RAMP_HISTORY") == "1")
                await CheckRampHistoryAsync(evidence, list, details, until);
            press((Button)StudioWindowContract.FindVisible(RootShell, "CaptureModeButton")!);
            await until(() => QcCenterPage.Visibility != Visibility.Visible, "return to RF monitor");
        }
        choices.SelectedItem = file;
        OutputPath.Text = originalFolder;
    }

    private void CheckReceiverMeterWindow(string evidence)
    {
        ClearRfMeasurements();
        var first = new SignalCapture.RfMeasurement(4, 128, new(-1, 127, 0, 1, [127], PositiveClips: 1),
            new(-128, 1, 0, 1, [-128], NegativeClips: 1));
        var last = new SignalCapture.RfMeasurement(8, 128,
            new SignalCapture.RfLevels(-2, 32, 1, 1, [32], PositiveClips: 1) { PositiveShortPeak = 16 },
            new SignalCapture.RfLevels(-64, 2, 2, 1, [-64], NegativeClips: 1) { NegativeShortPeak = 32 });
        ReportRfMeasurement(first);
        ReportRfMeasurement(last);
        RenderRfMeasurement(final: true);
        var i = (Controls.RfPeakMeter)RfMeterRack.FindName("RfMeterA");
        var q = (Controls.RfPeakMeter)RfMeterRack.FindName("RfMeterB");
        var iPeak = (FrameworkElement)i.FindName("HoldHigh");
        var qPeak = (FrameworkElement)q.FindName("HoldLow");
        double iFill = ((Microsoft.UI.Xaml.Media.RectangleGeometry)i.FindName("PositiveClip")).Rect.Height;
        double qFill = ((Microsoft.UI.Xaml.Media.RectangleGeometry)q.FindName("NegativeClip")).Rect.Height;
        var high = Canvas.GetTop(iPeak);
        var low = Canvas.GetTop(qPeak) + qPeak.Height;
        if (Math.Abs(high) > .001 || Math.Abs(low - 200) > .001 ||
            Math.Abs(iFill - 1600d / 127) > .001 || Math.Abs(qFill - 25) > .001 ||
            !ReferenceEquals(displayedRfMeasurement, last))
            throw new InvalidOperationException($"Unexpected receiver peaks {high}/{low} or meter fill {iFill}/{qFill}");
        File.WriteAllText(Path.Combine(evidence, "rf-meter-window.json"),
            JsonSerializer.Serialize(new { high, low, iFill, qFill, last.Frames }));
        ClearRfMeasurements();
    }

    internal async void CheckRfWindow(string evidence)
    {
        CaptureRack.Monitoring.Rf.RfFileMonitorSession? Reader() => StudioWindowContract.ReadFileReader(this);
        async Task Until(Func<bool> ready, string stage)
        {
            File.AppendAllText(Path.Combine(evidence, "rf-steps.log"), stage + Environment.NewLine);
            var time = Stopwatch.StartNew();
            while (!ready())
            {
                if (time.Elapsed.TotalSeconds > 30) throw new TimeoutException(stage);
                await Task.Delay(25);
            }
        }
        static void Press(Button button)
        {
            if (!button.IsEnabled) throw new InvalidOperationException(button.Name);
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button) ?? new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        }
        double[] Bounds(FrameworkElement element)
        {
            var origin = element.TransformToVisual(RootShell).TransformPoint(new Point());
            return [origin.X, origin.Y, element.ActualWidth, element.ActualHeight];
        }
        try
        {
            await Until(() => settingsReady && CanOpenRfPlayback, "RF file source");
            var statuses = new Dictionary<string, string>();
            var commands = new Dictionary<string, object>();
            var statusText = (TextBlock)FooterRightCluster.FindName("StatusTitleText");
            void TraceCommands(string phase)
            {
                commands.Add(phase, new
                {
                    open = CanOpenRfPlayback, seek = RfSeek.IsEnabled, play = RfPlaybackBar.RfPlayPauseButton.IsEnabled,
                    previous = RfPlaybackBar.RfStepBack.IsEnabled, next = RfPlaybackBar.RfStepForward.IsEnabled,
                    reset = RfPlaybackBar.RfFieldHoldButton.Visibility == Visibility.Visible && RfPlaybackBar.RfFieldHoldButton.IsEnabled
                });
                File.WriteAllText(Path.Combine(evidence, "rf-commands.json"), JsonSerializer.Serialize(commands));
            }

            void TraceStatus(string phase)
            {
                if (statusText.Text != L(statusTitle) || SignalStatus.Title != statusText.Text)
                    throw new InvalidDataException("Stale RF footer title at " + phase);
                statuses.Add(phase, $"{statusTitle}/{SignalStatus.Severity}");
                // Pausing during acquisition may or may not have produced a field yet.
                // Check the step buttons at a deterministic paused position instead.
                if (phase is not ("opening" or "paused")) TraceCommands(phase);
                File.WriteAllText(Path.Combine(evidence, "rf-status.json"), JsonSerializer.Serialize(statuses));
            }
            TraceStatus("empty");
            CheckReceiverMeterWindow(evidence);
            var panel = (CaptureRack.Studio.StudioRfInspector)rfInspector.FindName("RfPanel");
            if (Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_RF_HISTORY") is { } history)
                await CheckOrdinaryRfHistoryAsync(evidence, history == "1", Press, Until);
            StudioWindowContract.CheckRfDeviceScan(panel.SourceCard, false, L("Refresh"), L("Device"), L("RfCopyDiagnostics"));
            StudioWindowContract.CheckPlaceholder(PreviewPlaceholder, true, false,
                L("RfOpenFile"), L("RfPlaybackDropHint"), L("RfOpenFile"), openFile: true);
            StudioWindowContract.CheckCommandHint(RfPlaybackBar, "RfPlayPauseButton", L("RfPlaybackDropHint"));
            StudioWindowContract.CheckRfTimeline(RfPlaybackBar, L("RfPlaybackDropHint"), "--:--:--.- / --:--:--.-", false);
            AppWindow.Move(new Windows.Graphics.PointInt32(80, 80));
            (AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter)?.Maximize();
            int attempts = 0;
            var statusChange = statusText.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            {
                if (statusTitle == "StudioRfOpeningFile" && !statuses.ContainsKey("opening")) TraceStatus("opening");
            });
            try
            {
                await StudioWindowContract.CheckRfFilePickerAsync(panel.SourceCard.FilePicker, evidence, async path =>
                {
                    await OpenRfPlaybackPathAsync(path);
                    TraceStatus($"picker-{++attempts}");
                }, L("RfOpenFile"), L("RfOpeningFile"));
            }
            finally { statusText.UnregisterPropertyChangedCallback(TextBlock.TextProperty, statusChange); }
            await StudioWindowContract.CheckRfMeterFilesAsync(RootShell, RfStage, evidence, OpenRfPlaybackPathAsync, Press, Until);
            await CheckRfSliderKeysAsync(evidence, Until);
            var path = StudioWindowContract.WriteRfSpectrumFixture(evidence);
            await OpenRfPlaybackPathAsync(path);
            StudioWindowContract.CheckRfTimeline(RfPlaybackBar, Path.GetFileName(path), "00:00:00.0 / 00:00:00.0", true);
            await StudioWindowContract.CheckRfSliderAsync(RfPlaybackBar, RfSeek, () => playbackPosition, Reader, Until, evidence);
            await StudioWindowContract.CheckPausedRfRateAsync(panel.SourceCard.FileRate, RfSeek, Reader, Until);
            StudioWindowContract.CheckPlaceholder(PreviewPlaceholder, true, false,
                L("RfNoVideoModeTitle"), L("RfNoVideoModeHint"), L("RfPlay"));
            Press(LayoutFocusBtn);
            // The previous I/Q file has two meter columns. Wait for the mono file to arrange its one column.
            await Until(() =>
            {
                RootShell.UpdateLayout();
                return StudioWindowContract.FindVisible(RootShell, "RfMeterB") == null &&
                    AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
                        { State: Microsoft.UI.Windowing.OverlappedPresenterState.Maximized } &&
                    Math.Abs(RootShell.ActualWidth * RootShell.XamlRoot.RasterizationScale - AppWindow.ClientSize.Width) < 2 &&
                    StudioWindowContract.FindVisible(RootShell, "PreviewSurface") == PreviewSurface &&
                    Math.Abs(PreviewSurface.ActualWidth - PreviewSurface.Width) < 1;
            }, "maximized mono focus picture");
            // The preceding checkout registers three native drop targets. Exercise the same
            // points against the shared workspace handler when comparing the newer checkout.
            var pick = panel.SourceCard.PlaybackFilePanel;
            var resolver = GetType().Assembly.GetType("CaptureRack.Studio.StudioRfFileDrop")?
                .GetMethod("SurfaceAt", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            foreach (var surface in new FrameworkElement[] { PreviewMonitorHousing, RfPlaybackBar, pick })
            {
                if (surface.ActualWidth <= 0 || surface.ActualHeight <= 0)
                    throw new InvalidOperationException("Unarranged file drop target: " + surface.Name);
                var point = surface.TransformToVisual(RootShell).TransformPoint(new Point(surface.ActualWidth / 2, surface.ActualHeight / 2));
                if (resolver == null ? !surface.AllowDrop :
                    !ReferenceEquals(resolver.Invoke(null, [RootShell, point, PreviewMonitorHousing, RfPlaybackBar, pick, InspectorPanel]), surface))
                    throw new InvalidOperationException("RF file drop target mismatch: " + surface.Name);
            }
            // The RF-only split can collapse the picture and leave its previous arranged bounds on WinUI.
            var geometry = new Dictionary<string, double[]> { [PreviewSurface.Name] = Bounds(PreviewSurface) };
            Press(LayoutSplitBtn);
            RfScopeSource.SelectedIndex = 0;
            await Until(() => RfTraceA.Points.Count == 256 && RfScopeViewbox.ActualHeight > 0, "paused ADC waveform");
            await Task.Delay(400);
            RootShell.UpdateLayout();
            var points = RfTraceA.Points.Select(p => new[] { p.X, p.Y }).ToArray();
            var monitor = Reader()!;
            foreach (var element in new FrameworkElement[] { RfScopeViewbox, StudioWindowContract.FindVisible(RootShell, "RfMeterA")!, RfSeek, RfPlaybackBar.RfPlayPauseButton })
                geometry[element.Name] = Bounds(element);
            var sample = monitor.Snapshot.Position;
            var options = rfInspector.PreviewOptions;
            var selectors = StudioWindowContract.FindVisible(options, "Selectors") ?? options;
            var family = (ComboBox)selectors.FindName("PreviewTypeBox");
            var decoderButton = (Button)StudioWindowContract.FindVisible(options, "DecoderOptionsButton")!;
            geometry[decoderButton.Name] = Bounds(decoderButton);
            var before = Bounds(family);
            family.IsDropDownOpen = true;
            var popupField = family.GetType().GetField("popupBorder", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            await Until(() => popupField?.GetValue(family) is FrameworkElement popup &&
                popup.ActualWidth == family.ActualWidth, "decoder popup matches its button");
            family.IsDropDownOpen = false;
            RootShell.UpdateLayout();
            if (!Bounds(family).SequenceEqual(before)) throw new InvalidOperationException("Decoder selector moved.");
            RfScopeSource.SelectedIndex = 5;
            await Until(() => monitor.Spectrum != null && ScopeFft.ActualWidth > 0, "paused FFT");
            var spectrum = monitor.Spectrum!;
            var peak = spectrum.Levels.Max();
            var bin = Array.IndexOf(spectrum.Levels, peak);
            if (bin != 1024 || Math.Abs(peak + 6.0206) > 0.1) throw new InvalidOperationException($"FFT {bin} {peak}");
            await StudioWindowContract.CheckRfSpectrumPanelsAsync(ScopeFft, SpectrumBody.InstrumentFft,
                () => Press(LayoutFocusBtn), () => Press(LayoutSpectrumBtn), position => RfSeek.Value = position / 20_000_000d, Until);
            Press(LayoutSplitBtn);
            File.Move(path, path + ".away");
            try
            {
                var previousMessage = SignalStatus.Message;
                family.SelectedIndex = 1;
                await Until(() => !fieldSearch.IsPending && SignalStatus.Severity == InfoBarSeverity.Error &&
                    SignalStatus.Message != previousMessage, "paused decoder missing source");
                TraceStatus("decode-failed");
            }
            finally { File.Move(path + ".away", path); }
            StudioWindowContract.CheckRfComponents(RfScopeSource, true);
            family.SelectedIndex = 0;
            StudioWindowContract.CheckRfComponents(RfScopeSource, false);
            await Until(() => !fieldSearch.IsPending, "return to RF only");
            TraceStatus("decode-reset");
            Press(LayoutSpectrumBtn);
            await StudioWindowContract.CheckRfPagePlaybackAsync(RootShell, evidence, OpenRfPlaybackPathAsync, Reader,
                RfPlaybackBar.RfPlayPauseButton, RfSeek, Press, Until, L("StudioRfPlaying"), L("StudioRfFileEnd"));
            Press(LayoutSplitBtn);
            foreach (bool pal in new[] { false, true })
            {
                string system = pal ? "pal" : "ntsc";
                string composite = Path.Combine(evidence, system + "_20msps.s16");
                long target;
                using (var stream = File.Create(composite))
                {
                    var block = CompositeFixture.Generate(pal);
                    for (int i = 0; i < 24; i++) stream.Write(MemoryMarshal.AsBytes(block.AsSpan()));
                    target = stream.Length / 4;
                }
                await OpenRfPlaybackPathAsync(composite);
                family.SelectedIndex = 1;
                ((ComboBox)selectors.FindName("VideoStandard")).SelectedIndex = pal ? 1 : 0;
                var decodeButtonBounds = Bounds(decoderButton);
                decoderButton.Flyout.ShowAt(decoderButton);
                await Until(() => decoderButton.Flyout.IsOpen, "native decoder options");
                var flyout = (FrameworkElement)((Flyout)decoderButton.Flyout).Content;
                await Until(() => StudioWindowContract.FindVisible(flyout, "Region") is ComboBox, "arranged raster selector");
                ((ComboBox)StudioWindowContract.FindVisible(flyout, "Region")!).SelectedIndex = 1;
                var fieldView = (ComboBox)StudioWindowContract.FindVisible(flyout, "FieldView")!;
                decoderButton.Flyout.Hide();
                if (!Bounds(decoderButton).SequenceEqual(decodeButtonBounds)) throw new InvalidOperationException("Decoder button moved.");
                RfSeek.Value = (double)target / rfInspector.PlaybackFile!.Rate;
                int height = pal ? 625 : 525;
                await Until(() => heldPair != null && previewFrame?.SourceTag is RfPreviewDecoder.FieldPair rendered &&
                    ReferenceEquals(rendered.First, heldPair.First) &&
                    previewBitmap?.PixelHeight == height, system + " paused full raster");
                long anchor = new RfFieldInspection(heldPair!, 0).Position(rfInspector.PlaybackFile!);
                var rows = new List<object>();
                for (int plane = 0; plane < 3; plane++)
                {
                    RfScopeSource.SelectedIndex = 2 + plane;
                    if (RfTraceA.Points.Count != previewBitmap!.PixelWidth)
                        throw new InvalidOperationException(system + " scope width");
                    rows.Add(new { label = RfScopeValue.Text, scale = RfScaleHigh.Text,
                        points = RfTraceA.Points.Select(p => new[] { p.X, p.Y }).ToArray() });
                }
                if (!pal)
                    await StudioWindowContract.CheckPausedPictureRateAsync(panel.SourceCard.FileRate, RfSeek, target,
                        () => !fieldSearch.IsPending && !fieldRenders.IsPending,
                        () => previewFrame?.SourceTag is RfPreviewDecoder.FieldPair pair ? new RfFieldInspection(pair, 0).Position(rfInspector.PlaybackFile!) : null,
                        () => RfTraceA.Points.ToArray(), Until, evidence);
                var fieldRaster = ((RfPreviewDecoder.FieldPair)previewFrame!.SourceTag!).Geometry
                    ?? throw new InvalidDataException("Missing raster on the displayed field pair.");
                foreach (var safe in new[] { false, true })
                foreach (var crop in new[] { false, true })
                {
                    SetSafeArea(safe);
                    SetNtsc480Guide(crop);
                    RootShell.UpdateLayout();
                    StudioWindowContract.CheckPictureGuides(PreviewImage, PreviewSurface.Width, PreviewSurface.Height,
                        fieldRaster, safe, crop && !pal);
                }
                SetPreviewFullscreen(true);
                await Until(() =>
                {
                    if (fullscreenWindow is not { } window || window.Content is not FrameworkElement root ||
                        root.XamlRoot == null || !ReferenceEquals(window.PreviewImageControl.Source, previewBitmap)) return false;
                    root.UpdateLayout();
                    var bounds = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(window.AppWindow.Id,
                        Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).OuterBounds;
                    var client = window.AppWindow.ClientSize;
                    var scale = root.XamlRoot.RasterizationScale;
                    var image = window.PreviewImageControl;
                    // A nonempty image can already be arranged to the old window size during the presenter transition.
                    return client.Width == bounds.Width && client.Height == bounds.Height &&
                        Math.Abs(root.ActualWidth * scale - client.Width) < 2 && Math.Abs(root.ActualHeight * scale - client.Height) < 2 &&
                        (Math.Abs(image.ActualWidth * scale - client.Width) < 2 || Math.Abs(image.ActualHeight * scale - client.Height) < 2);
                }, system + " fullscreen held picture at display size");
                var transport = fullscreenWindow!.Transport;
                StudioWindowContract.CheckRfFullscreenButtons(RfPlaybackBar, transport, "Play");
                if (transport.PlaybackButton.Visibility != Visibility.Visible || transport.ClockText.Visibility != Visibility.Visible ||
                    transport.StepForwardButton.Visibility != Visibility.Visible || transport.RecordButton.Visibility != Visibility.Collapsed)
                    throw new InvalidDataException("Incomplete fullscreen file transport for " + system);
                var picture = fullscreenWindow.PreviewImageControl;
                var layers = (CaptureRack.Studio.StudioPreviewPicture)picture.Parent;
                layers.UpdateLayout();
                var surface = (Border)((FrameworkElement)layers.Parent).Parent;
                StudioWindowContract.CheckPictureGuides(picture, surface.Width, surface.Height, fieldRaster, true, !pal);
                using var bytes = previewBitmap!.PixelBuffer.AsStream();
                var fullscreen = new
                {
                    previewBitmap.PixelWidth, previewBitmap.PixelHeight,
                    picture.ActualWidth, picture.ActualHeight,
                    hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
                    safe = layers.Guides.Visibility.ToString(),
                    crop = layers.Crop.Visibility.ToString(),
                    top = layers.TopBand.Height, bottom = layers.BottomBand.Height
                };
                if (!transport.ExitButton.Focus(FocusState.Keyboard))
                    throw new InvalidDataException("Cannot focus the fullscreen RF transport.");
                await StudioWindowContract.CheckRfFullscreenStepsAsync(transport, anchor, () => playbackPosition,
                    () => (previewFrame?.SourceTag as RfPreviewDecoder.FieldPair)?.FieldMode ?? -1, Press,
                    forward => SendRfKey(fullscreenWindow!, forward ? 0x27 : 0x25, forward ? 0x4d : 0x4b), Until);
                SetPreviewFullscreen(false);
                await Until(() => !previewFullscreen, system + " return to paused studio");
                var captions = new List<string>();
                foreach (int mode in new[] { 0, 2, 3, 0 })
                {
                    fieldView.SelectedIndex = mode;
                    await Until(() => (previewFrame?.SourceTag as RfPreviewDecoder.FieldPair)?.FieldMode == mode &&
                        previewBitmap != null && PreviewDetail.Text.Contains($"{previewBitmap.PixelWidth} × {previewBitmap.PixelHeight} ") &&
                        PreviewDetail.Text.EndsWith(" · 1 displayed", StringComparison.Ordinal), system + " held caption for mode " + mode);
                    captions.Add(PreviewDetail.Text);
                }
                File.WriteAllText(Path.Combine(evidence, system + ".json"), JsonSerializer.Serialize(new { anchor, rows, fullscreen, captions }));
                await StudioWindowContract.CheckRfFieldHoldAsync(fieldView, RfPlaybackBar.RfStepBack, RfPlaybackBar.RfStepForward, RfPlaybackBar.RfFieldHoldButton, () => playbackPosition,
                    () => (previewFrame?.SourceTag as RfPreviewDecoder.FieldPair)?.FieldMode ?? -1, Press, Until);
            }
            // The generated PAL source is still paused on the calibrated field. Exercise the
            // normal transport and both window transitions without needing a private tape.
            await Until(() => RfPlaybackBar.RfPlayPauseButton.IsEnabled, "ready to resume held PAL frame");
            TraceCommands("held");
            Press(RfPlaybackBar.RfPlayPauseButton);
            await Until(() => rfSession.PreviewActive && PreviewFullscreenButton.IsEnabled, "resumed PAL preview");
            TraceStatus("playing");
            var fullscreenSession = Reader();
            Press(PreviewFullscreenButton);
            await Until(() => previewFullscreen, "enter generated PAL fullscreen");
            StudioWindowContract.CheckRfFullscreenButtons(RfPlaybackBar, fullscreenWindow!.Transport, "Pause");
            SetPreviewFullscreen(false);
            await Until(() => !previewFullscreen, "exit generated PAL fullscreen");
            if (fullscreenSession == null || !ReferenceEquals(Reader(), fullscreenSession))
                throw new InvalidOperationException("Fullscreen replaced the RF file session.");
            Press(RfPlaybackBar.RfPlayPauseButton);
            await Until(() => !rfSession.PreviewActive, "pause after fullscreen");

            TraceStatus("paused");
            await OpenRfPlaybackPathAsync(StudioWindowContract.WritePalWithDropout(evidence));
            RfScopeSource.SelectedIndex = 2;
            await Until(() => RfPlaybackBar.RfPlayPauseButton.IsEnabled, "ready to play RF dropout");
            Press(RfPlaybackBar.RfPlayPauseButton);
            await Until(() => rfSession.PreviewActive && previewBitmap != null && RfTraceA.Points.Count > 0, "RF picture before dropout");
            var gapSession = Reader()!;
            await StudioWindowContract.SwitchDecoderDuringDropoutAsync(RfStage, options.DecoderMenu.ThreadBudgetPart,
                () => gapSession.Snapshot.Position, () => PreviewImage.Source, () => RfTraceA.Points.Count > 0, Until);
            await Until(() => previewBitmap == null && PreviewImage.Source == null && RfTraceA.Points.Count == 0 &&
                WaveformPlot.Source == null && VectorPlot.Source == null && rfSession.PreviewActive, "expired picture and scopes");
            await Until(() => previewBitmap != null && RfTraceA.Points.Count > 0 && rfSession.PreviewActive, "RF picture after dropout");
            await StudioWindowContract.SeekPlayingVideoAsync(RfStage, options.DecoderMenu.ThreadBudgetPart,
                sample => RfSeek.Value = sample / (double)gapSession.File.Rate,
                () => gapSession.Snapshot.Position, () => Reader() == gapSession && gapSession.Snapshot.IsPlaying,
                () => PreviewImage.Source, () => RfTraceA.Points.Count > 0, Until);
            await StudioWindowContract.CheckRfNonVideoSwitchesAsync(family, () => (ComboBox)selectors.FindName("VhsProfile"),
                () => RfHasAudio, () => PreviewImage.Source != null, () => WaveformPlot.Source == null && VectorPlot.Source == null,
                () => Reader() == gapSession && rfSession.PreviewActive, Until);
            if (Reader() != gapSession) throw new InvalidDataException("RF dropout replaced the reader.");
            await StudioWindowContract.SeekPlayingVideoToEndAsync(gapSession.File.Samples, sample => RfSeek.Value = sample / (double)gapSession.File.Rate,
                async () =>
                {
                    SetPreviewFullscreen(true);
                    await Until(() => previewFullscreen && fullscreenWindow?.Transport.PlaybackButton.IsEnabled == true, "fullscreen at explicit EOF");
                    TraceStatus("end");
                    var full = fullscreenWindow!.Transport;
                    var caption = full.PlaybackLabel.Text;
                    StudioWindowContract.CheckRfFullscreenButtons(RfPlaybackBar, full, caption);
                    File.WriteAllText(Path.Combine(evidence, "rf-end-action.txt"), caption);
                    Press(full.PlaybackButton);
                    await Until(() => rfSession.PreviewActive, "replay from the fullscreen button");
                    TraceStatus("replay");
                    SetPreviewFullscreen(false);
                }, () => playbackPosition,
                () => !rfSession.PreviewActive && RfPlaybackBar.RfPlayPauseButton.IsEnabled,
                () => PreviewImage.Source != null, () => RfTraceA.Points.Count > 0, Until);
            Press(RfPlaybackBar.RfPlayPauseButton);
            await Until(() => !rfSession.PreviewActive, "pause recovered RF preview");

            if (Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_TAPE") is { Length: > 0 } tape)
            {
                await OpenRfPlaybackPathAsync(tape);
                ((ComboBox)selectors.FindName("VhsStandard")).SelectedIndex = 1;
                family.SelectedIndex = 4;
                await Until(() => RfPlaybackBar.RfPlayPauseButton.IsEnabled, "ready to play selected tape");
                Press(RfPlaybackBar.RfPlayPauseButton);
                await Until(() => rfSession.PreviewActive && previewBitmap != null && heldPair != null, "decoded PAL tape");
                var first = heldPair!.First;
                await Until(() => heldPair != null && !ReferenceEquals(heldPair.First, first), "advancing PAL tape");
                monitor = Reader()!;
                Press(PreviewFullscreenButton);
                await Until(() => previewFullscreen, "enter fullscreen");
                SetPreviewFullscreen(false);
                await Until(() => !previewFullscreen, "exit fullscreen");
                if (!ReferenceEquals(monitor, Reader())) throw new InvalidOperationException("Receiver reopened.");
                Press(RfPlaybackBar.RfPlayPauseButton);
                await Until(() => !rfSession.PreviewActive, "pause decoded tape");
            }

            // Drive the same production selectors on the baseline and candidate and compare their choices.
            var decoderChoices = new List<object>();
            ComboBox Box(string name) => (ComboBox)selectors.FindName(name);
            foreach (int familyIndex in new[] { 1, 2, 3, 4 })
            {
                family.SelectedIndex = familyIndex;
                var standard = Box(familyIndex == 4 ? "VhsStandard" : "VideoStandard");
                for (int si = 0; si < standard.Items.Count; si++)
                {
                    standard.SelectedIndex = si;
                    var profile = familyIndex switch { 2 => Box("BetaProfile"), 3 => Box("LdTrack"), 4 => Box("VhsProfile"), _ => null };
                    options.Update(true, true, false, 20_000_000);
                    for (int pi = 0; pi < (profile?.Items.Count ?? 1); pi++)
                    {
                        bool enabled = profile == null || ((ComboBoxItem)profile.Items[pi]).IsEnabled;
                        if (enabled && profile != null) profile.SelectedIndex = pi;
                        decoderChoices.Add(new { familyIndex, si, pi, enabled, type = enabled ? options.PreviewType.ToString() : null,
                            audio = enabled && options.HasAudio, ntsc = enabled && options.HasNtscPicture });
                    }
                }
            }
            family.SelectedIndex = 3;
            Box("LdTrack").SelectedIndex = 1;
            await Until(() => RfHasAudio && RfHasVideoOutput, "LaserDisc picture and PCM selected");
            Press(LayoutFocusBtn);
            SetPreviewFullscreen(true);
            await Until(() => previewFullscreen && fullscreenWindow != null, "fullscreen LaserDisc monitor");
            await StudioWindowContract.CheckFullscreenListeningAsync(fullscreenWindow!.Transport,
                (Button)monitorOptionsBar.FindName("AudioMonitorMuteButton"), Press, Until);
            SetPreviewFullscreen(false);
            await Until(() => !previewFullscreen, "exit LaserDisc monitor");
            family.SelectedIndex = 4;
            var listeningStates = new List<bool>();
            void CheckListen(bool expected)
            {
                ApplyPreviewOptionsToUi();
                var button = (Button)monitorOptionsBar.FindName("AudioMonitorMuteButton");
                var tip = ToolTipService.GetToolTip(button) as string;
                if (tip != L(expected ? "AudioMonitorOnTooltip" : "AudioMonitorOffTooltip"))
                    throw new InvalidOperationException($"Unexpected speaker state: {tip}");
                listeningStates.Add(expected);
            }
            Box("VhsStandard").SelectedIndex = 0;
            Box("VhsProfile").SelectedIndex = 2;
            await Until(() => RfHasAudio, "RF audio track selected");
            SetAudioMonitorVolume(.8);
            CheckListen(true);
            ToggleAudioMonitor();
            CheckListen(false);
            family.SelectedIndex = 0;
            await Until(() => !RfHasAudio, "ordinary listening choice");
            CheckListen(false);
            family.SelectedIndex = 4;
            Box("VhsProfile").SelectedIndex = 2;
            await Until(() => RfHasAudio, "restore RF audio track");
            CheckListen(false);
            ToggleAudioMonitor();
            CheckListen(true);
            SetAudioMonitorVolume(0);
            CheckListen(false);
            SetAudioMonitorVolume(.8);
            CheckListen(true);
            await CheckRfTuningRequestsAsync(evidence);
            var restored = new List<RfSettings>();
            foreach (var saved in new RfSettings[]
            {
                new(),
                new() { DeviceKey = "rf:playback", FormatIndex = 2, DddRateMsps = 10, Sw401 = "1111",
                    TestRamp = true, RtlCustomRate = true, RtlSampleRateHz = 1_150_000, RtlCustomFrequency = true,
                    RtlFrequencyHz = 1_600_000, RtlModeIndex = 1, RtlVgaIndex = 4, PreviewTypeIndex = 5,
                    PalPreview = true, FieldViewIndex = 1, FullRaster = true, PreviewDecodeThreads = 2 },
                new() { FormatIndex = 12, DddRateMsps = 13, Sw401 = "invalid", RtlFrequencyHz = 0,
                    RtlSampleRateHz = -1, RtlVgaIndex = 27, PreviewTypeIndex = 7, VhsProfileIndex = 2 },
                new() { RtlFrequencyHz = 1_550_001, RtlSampleRateHz = 1_024_000, PreviewTypeIndex = 3,
                    LdTrackIndex = 3, Ac3DelayMs = 260, CvbsRestore = true }
            })
            {
                rfInspector.RestoreSettings(saved);
                options.Update(true, true, false, 40_000_000);
                restored.Add(rfInspector.ExportSettings());
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_HIFI") is { Length: > 0 } hifi)
            {
                foreach (bool focus in new[] { false, true })
                {
                    Press(focus ? LayoutFocusBtn : LayoutSplitBtn);
                    await OpenRfPlaybackPathAsync(hifi);
                    await Until(() => IsRfHifiFile && RfPlaybackBar.RfPlayPauseButton.IsEnabled, "opened stereo Hi-Fi fixture");
                    StudioWindowContract.CheckHiFiLayout((Grid)MonitorViewport.FindName("PictureSlot"), focus);
                }
                Press(LayoutSpectrumBtn);
                await Until(() => InstrumentDeck.RfSpectrumSwitcher.Visibility == Visibility.Visible, "RF spectrum selector");
                if (!ShowRfPcmSpectrum) Press(InstrumentDeck.RfSpectrumPcmBtn);
                var left = (TextBlock)StereoMeter.FindName("LeftLevel");
                var right = (TextBlock)StereoMeter.FindName("RightLevel");
                var waiting = (FrameworkElement)StereoMeter.FindName("WaitingStatusOverlay");
                bool Peak(TextBlock label) => double.TryParse(label.Text, out var db) && double.IsFinite(db);
                bool AudibleTrace() => waiting.Visibility == Visibility.Collapsed && Peak(left) && Peak(right) &&
                    SpectrumBody.SpectrumTrace.Points.Count > 0;
                Press(RfPlaybackBar.RfPlayPauseButton);
                await Until(AudibleTrace, "locked Hi-Fi stereo and decoded PCM spectrum");
                StudioWindowContract.CheckPcmReselection(InstrumentDeck.RfSpectrumPcmBtn, SpectrumBody.SpectrumTrace,
                    SpectrumBody.SpectrumPeakHold, Press);
                await Until(() => waiting.Visibility == Visibility.Visible && !Peak(left) && !Peak(right) &&
                    SpectrumBody.SpectrumTrace.Points.Count == 0, "cleared Hi-Fi meters and trace during carrier loss");
                Press(LayoutFocusBtn);
                await Until(() => waiting.Visibility == Visibility.Collapsed && Peak(left) && Peak(right), "relocked in focus");
                Press(LayoutSpectrumBtn);
                await Until(AudibleTrace, "restored PCM spectrum after focus");
                var audioReader = Reader()!;
                await StudioWindowContract.SeekPlayingHiFiAsync(sample => RfSeek.Value = sample / (double)audioReader.File.Rate,
                    () => audioReader.Snapshot.Position, () => Reader() == audioReader && audioReader.Snapshot.IsPlaying,
                    AudibleTrace, () => waiting.Visibility == Visibility.Visible && !Peak(left) && !Peak(right) &&
                        SpectrumBody.SpectrumTrace.Points.Count == 0, Until);
                Press(RfPlaybackBar.RfPlayPauseButton);
                await Until(() => !rfSession.PreviewActive, "paused Hi-Fi fixture");
            }
            family.SelectedIndex = 0;
            await StudioWindowContract.ReplacePlayingFileBeforeCloseAsync(evidence, OpenRfPlaybackPathAsync,
                () => Press(RfPlaybackBar.RfPlayPauseButton), Reader, Until);
            File.WriteAllText(Path.Combine(evidence, "rf-window.json"), JsonSerializer.Serialize(new { geometry, points, bin, peak, sample, decoderChoices, listeningStates, restored }));
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(evidence, "error.txt"), ex.ToString()); }
        finally { RequestFixtureClose(); }
    }
}
