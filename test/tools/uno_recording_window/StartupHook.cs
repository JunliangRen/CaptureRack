using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

// Loaded only by the desktop acceptance runner. Drive the controls of the published application.
public static partial class StartupHook
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static FrameworkElement Part(FrameworkElement owner, string name) =>
        owner.FindName(name) as FrameworkElement ??
        owner.GetType().GetProperty(name, Members)?.GetValue(owner) as FrameworkElement ??
        owner.GetType().GetField(name, Members)?.GetValue(owner) as FrameworkElement ??
        Descendants(owner).OfType<FrameworkElement>().FirstOrDefault(e => e.Name == name) ??
        throw new InvalidOperationException($"Missing {owner.Name}.{name}");

    private static Func<string, string> Labels(FrameworkElement card)
    {
        var assembly = card.GetType().Assembly;
        var labels = new System.Resources.ResourceManager("CaptureRack.Studio.Labels", assembly);
        var culture = (System.Globalization.CultureInfo)assembly.GetType("CaptureRack.Uno.StudioLabels", true)!
            .GetProperty("Culture", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        return key => labels.GetString(key, culture)!;
    }

    private static void CheckDestination(FrameworkElement card, bool editable) =>
        StudioWindowContract.CheckDestination(card, editable, Labels(card));

    private static RecordedClipQcQueue RecordingQc(FrameworkElement page) =>
        (RecordedClipQcQueue)page.GetType().GetField("recordedQc", Members)!.GetValue(page)!;

    private static TaskCompletionSource HoldQc(RecordedClipQcQueue queue)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = queue.EnqueueOnWorker(Path.Combine(Evidence, "held-qc.mov"), () => release.Task);
        return release;
    }

    private static async Task CheckFullscreenSignalAsync(FrameworkElement page)
    {
        var monitor = (FrameworkElement)page.FindName("MonitorContent");
        var toolbar = Part(monitor, "Toolbar");
        var commands = Part(monitor, "FullCommands");
        var preview = (Button)Part(monitor, "PreviewButton");
        var record = (Button)Part(Part(monitor, "CaptureCommands"), "RecordButton");
        var picture = Part(Part(monitor, "MonitorViewport"), "MonitorPicture");
        var options = Part(monitor, "Options");
        var safe = (CheckBox)Part(options, "SafeAreaCheckBox");
        var crop = (CheckBox)Part(options, "Ntsc480GuideCheckBox");
        if (safe.IsChecked != true) Press(safe);
        if (crop.IsChecked != true) Press(crop);
        var layers = Part(picture, "PictureLayers");
        void CheckLayers(bool hasPicture)
        {
            var expected = hasPicture ? Visibility.Visible : Visibility.Collapsed;
            if (Part(layers, "SafeAreaOverlay").Visibility != expected ||
                Part(layers, "Ntsc480GuideOverlay").Visibility != expected)
                throw new InvalidDataException($"Test-signal reference layers did not follow the displayed picture ({hasPicture}).");
        }
        CheckLayers(false);
        ((ComboBox)Part(monitor, "Scenario")).SelectedIndex = 1;
        bool Writing() => (bool)monitor.GetType().GetProperty("WritingClip", Members)!.GetValue(monitor)!;
        var label = (TextBlock)Part(commands, "StatusText");
        var stageLabel = (TextBlock)Part(toolbar, "StageSignalText");
        var footer = (TextBlock)Part(Part(monitor, "StatusFooter"), "StatusTitleText");
        var dot = (Microsoft.UI.Xaml.Shapes.Rectangle)Part(commands, "SignalDot");
        var stageDot = (Microsoft.UI.Xaml.Shapes.Rectangle)Part(toolbar, "StageSignalDot");
        bool Shows(string text) => label.Text == text && stageLabel.Text == text &&
            dot.Fill is Microsoft.UI.Xaml.Media.SolidColorBrush full && stageDot.Fill is Microsoft.UI.Xaml.Media.SolidColorBrush stage &&
            full.Color == stage.Color;

        if (!ReferenceEquals(record, StudioWindowContract.FindVisible(monitor, "RecordButton")))
            throw new InvalidDataException("Fullscreen preflight resolved a hidden recording command.");
        Press(preview);
        await Until(() => record.IsEnabled, "recordable test signal");
        StudioWindowContract.CheckTestSignalRack(Header(page), Labels(monitor), false);
        Press(record);
        await Until(() =>
        {
            if (Writing()) return true;
            if (((ProgressRing)Part(Part(monitor, "CapturePage"), "FooterFinalizingSpinner")).IsActive) return false;
            var detail = monitor.GetType().GetField("summaryHint", Members)!.GetValue(monitor);
            var session = (TestSignalMonitorSession?)monitor.GetType().GetField("session", Members)!.GetValue(monitor);
            throw new InvalidOperationException($"Fullscreen recording did not start: {detail}; footer={footer.Text}, " +
                $"stage={stageLabel.Text}, enabled={record.IsEnabled}, sourceReady={session?.CanStartRecording}.");
        }, "recording before fullscreen");
        StudioWindowContract.CheckTestSignalRack(Header(page), Labels(monitor), true);
        Press((Button)Part(picture, "PreviewFullscreenButton"));
        await Until(() => toolbar.Visibility == Visibility.Collapsed && stageLabel.Text == "视频已锁定", "fullscreen lock");
        StudioWindowContract.CheckCommandHint(Part(monitor, "CaptureCommands"), "StartButton",
            "请先停止录制，再停止预览。");
        StudioWindowContract.CheckCommandHint(commands, "RecordButton", null);
        var lockedColor = ((Microsoft.UI.Xaml.Media.SolidColorBrush)dot.Fill).Color;
        string recordingTitle = footer.Text;
        if (Part(commands, "PlaybackButtonHost").Visibility != Visibility.Collapsed || Part(commands, "AudioRouteText").Visibility != Visibility.Collapsed ||
            Part(commands, "ClockText").Visibility != Visibility.Visible || Part(commands, "RecordButtonHost").Visibility != Visibility.Visible)
            throw new InvalidDataException("Unexpected stereo recording transport in fullscreen.");
        await Until(() => stageLabel.Text == "视频未锁定", "fullscreen signal loss");
        CheckLayers(true);
        var lossColor = ((Microsoft.UI.Xaml.Media.SolidColorBrush)dot.Fill).Color;
        if (!Shows(stageLabel.Text) || lossColor == lockedColor || !Writing() || footer.Text != "无输入信号")
            throw new InvalidDataException($"Loss during recording: stage={stageLabel.Text}, fullscreen={label.Text}, locked={lockedColor}, loss={lossColor}, footer={footer.Text}, writing={Writing()}.");
        await Until(() => Shows("视频已锁定") && ((Microsoft.UI.Xaml.Media.SolidColorBrush)dot.Fill).Color == lockedColor, "fullscreen relock");
        CheckLayers(true);
        if (footer.Text != recordingTitle) throw new InvalidDataException("Relock did not restore the recording status.");
        Press((Button)Part(commands, "ExitButton"));
        await Until(() => toolbar.Visibility == Visibility.Visible && Writing() && record.IsEnabled, "return to recording");
        Press(record);
        await Until(() => !Writing() && preview.IsEnabled && record.IsEnabled, "finalized recording after relock");
        StudioWindowContract.CheckTestSignalRack(Header(page), Labels(monitor), false);
        Press(preview);
        await Until(() => stageLabel.Text == "待机", "idle after fullscreen recovery");
        CheckLayers(false);
        // Settings keeps the transport visible during background QC. Wait for this clip's
        // report and the UI completion before checking idle navigation on another source.
        await Until(() => Directory.EnumerateFiles(Evidence, "*.capture.json").Count() == 2 &&
            StudioWindowContract.FindVisible(page, "FooterQcActivePill") == null, "both layout recording checks finished");
    }

    private static async Task CheckCameraFullscreenAsync(FrameworkElement monitor, Func<long> displayed)
    {
        var picture = Part(Part(monitor, "MonitorViewport"), "MonitorPicture");
        var enter = (Button)Part(picture, "PreviewFullscreenButton");
        var toolbar = Part(monitor, "Toolbar");
        var footer = Part(monitor, "TransportFooter");
        var bar = Part(monitor, "FullscreenBar");
        Press(enter);
        await Until(() => toolbar.Visibility == Visibility.Collapsed && footer.Visibility == Visibility.Collapsed &&
            bar.Visibility == Visibility.Visible, "camera fullscreen picture and controls");
        long first = displayed();
        await Until(() => displayed() >= first + 3, "camera pictures advance in fullscreen");
        Press((Button)Part(Part(monitor, "FullCommands"), "ExitButton"));
        await Until(() => toolbar.Visibility == Visibility.Visible && footer.Visibility == Visibility.Visible &&
            bar.Visibility == Visibility.Collapsed, "restored camera workspace");
    }

    private static T RfPart<T>(UserControl workspace, string name) where T : FrameworkElement
    {
        FrameworkElement Scope(string id) => Part(workspace, id);
        var selectors = Scope("Selectors");
        FrameworkElement Decoder() => Scope("DecoderMenu");
        var family = (ComboBox)selectors.FindName("PreviewTypeBox");
        object? element = name switch
        {
            "DddRate" or "RtlMode" or "FrequencyPreset" or "RatePreset" or "Frequency" or "CustomRate" or
                "RtlErrorBanner" or "RtlSettingHint" or "LdfFormat" or "Format" or "Sw401" or "TestRamp" => Part(Scope("Tuning"), name),
            "ReceiverPreview" => Scope("ReceiverCommands").FindName("StartButton"),
            "RecordIq" => Scope("ReceiverCommands").FindName("RecordButton"),
            "Family" => family,
            "OptionsButton" => Part(Scope("DecoderToolbar"), "DecoderOptionsButton"),
            "Standard" => selectors.FindName(family.SelectedIndex == 4 ? "VhsStandard" : "VideoStandard"),
            "Profile" => selectors.FindName(family.SelectedIndex switch
            {
                2 => "BetaProfile", 3 => "LdTrack", _ => "VhsProfile"
            }),
            "PreviousField" => Scope("FileTransport").FindName("RfStepBack"),
            "NextField" => Scope("FileTransport").FindName("RfStepForward"),
            "WholeFrame" => Scope("FileTransport").FindName("RfFieldHoldButton"),
            "Progress" => Scope("Timeline").FindName("RfSeek"),
            "PlaybackPath" => Scope("FilePicker").FindName("PlaybackFilePath"),
            "OpenButton" => Scope("FilePicker").FindName("RfOpenFile"),
            "DecodedPicture" => Scope("PictureLayers").FindName("PreviewImage"),
            "ActiveBounds" => Scope("PictureLayers").FindName("SafeAreaOverlay"),
            "CropBands" => Scope("PictureLayers").FindName("Ntsc480GuideOverlay"),
            "CropTop" => Scope("PictureLayers").FindName("Ntsc480TopShade"),
            "CropBottom" => Scope("PictureLayers").FindName("Ntsc480BottomShade"),
            "LeftLevel" or "RightLevel" or "WaitingStatusOverlay" or "PreviewTrackStatus" => Scope("AudioMeter").FindName(name),
            "FieldView" => Decoder().FindName(name),
            "Raster" => Decoder().FindName("Region"),
            "Threads" => Decoder().FindName("ThreadBudget"),
            "RestoreCvbs" => Decoder().FindName("CvbsRestore"),
            "BetaAudio" => Decoder().FindName("BetaMonitorAudio"),
            "Ac3Delay" => Decoder().FindName(name),
            "Safe" => Part(Scope("MonitorOptions"), "SafeAreaCheckBox"),
            "Filter" => Part(Scope("MonitorOptions"), "PreviewDeinterlacePicker"),
            "Aspect" => Part(Scope("MonitorOptions"), "PreviewAspectPicker"),
            "Crop480" => Part(Scope("MonitorOptions"), "Ntsc480GuideCheckBox"),
            "Listen" => Part(Scope("MonitorOptions"), "AudioMonitorMuteButton"),
            _ => Part(workspace, name)
        };
        return element as T ?? throw new InvalidOperationException($"Missing {typeof(T).Name} '{name}'");
    }

    private static IEnumerable<object> ClipEntries(FrameworkElement page)
    {
        var history = page.GetType().GetField("reports", Members)!.GetValue(page)!;
        return ((System.Collections.IEnumerable)history.GetType().GetProperty("Entries")!.GetValue(history)!).Cast<object>();
    }

    private static Task WaitForRfReportAsync(FrameworkElement page, CaptureRack.SignalCapture.RfReceiverClip clip) =>
        Until(() => ClipEntries(page).Any(row => row.GetType().GetProperty("RfReport")?.GetValue(row)
            is CaptureRack.SignalCapture.RfClipReport report && report.MediaPath == clip.Path &&
            report.InputSamples == clip.InputSamples && report.WrittenSamples == clip.InputSamples),
            "RF history published for " + Path.GetFileName(clip.Path));

    private static bool HasPeak(TextBlock value) => double.TryParse(value.Text, out var db) && double.IsFinite(db);

    private static string Evidence => Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_CHECK")!;

    public static void Initialize()
    {
        if (Environment.GetCommandLineArgs().Contains("inspect-worker")) return;
        // Persisted camera sources may enumerate during MainPage construction.
        if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_AVCAMERA") is { } fixture)
            InstallAvCameraFixture(fixture);
        else if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_V4L2") is "fixture" or "restore")
            InstallV4l2Fixture();
        _ = Task.Run(AttachAsync);
    }

    private static async Task AttachAsync()
    {
        try
        {
            Window? window = null;
            await Until(() =>
            {
                var app = Application.Current;
                window = app?.GetType().GetField("window", Members)?.GetValue(app) as Window;
                return window?.Content is FrameworkElement;
            }, "window creation");
            if (!window!.DispatcherQueue.TryEnqueue(() =>
            {
                if (Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_BOUNDS") is { } file)
                    ObserveStudioBounds(window, file);
                else
                    _ = ExerciseAsync(window);
            }))
                throw new InvalidOperationException("The window dispatcher rejected the recording test.");
        }
        catch (Exception ex)
        {
            SaveError(ex);
            Environment.Exit(1); // The hook could not attach a dispatcher to close the test window.
        }
    }

    private static void SaveError(Exception ex) => File.WriteAllText(Path.Combine(Evidence, "error.txt"), ex.ToString());

    private static async Task Until(Func<bool> condition, string operation)
    {
        Console.WriteLine(operation);
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(90)) throw new TimeoutException(operation);
            await Task.Delay(30);
        }
    }

    private static FrameworkElement Header(FrameworkElement page) => (FrameworkElement)page.FindName("StudioHeader");

    private static void Navigate(FrameworkElement page, string command) =>
        Press((Button)((UserControl)Header(page).FindName("Navigation")).FindName(command));

    private static async Task<Button> ChooseSourceAsync(FrameworkElement page, string id)
    {
        var header = Header(page);
        string module = id switch { "DeckLink" => "blackmagic.decklink", "TestSignal" => "builtin.test-signal", "DirectShow" => "windows.directshow", "FireWire" => "windows.firewire", "Audio" => "windows.audio", "AvFoundation" => "macos.avfoundation", "V4L2" => "linux.v4l2", _ => "windows.signalcapture" };
        var trigger = (Button)header.FindName("QuickSourceButton");
        trigger.Flyout.ShowAt(trigger);
        var list = (ItemsControl)header.FindName("SourceRackList");
        Button? Choice() => Descendants(list).OfType<Button>().FirstOrDefault(item => Equals(item.Tag, module));
        await Until(() => Choice() != null, $"open source rack for {id}");
        Press(Choice()!);
        if (module == "windows.signalcapture")
        {
            var rf = (FrameworkElement)page.FindName("RfContent");
            var selector = (ComboBox)Part(rf, "SourceKind");
            CaptureRack.SignalCapture.RfDeviceChoice? ChoiceForSource() =>
                selector.Items.OfType<CaptureRack.SignalCapture.RfDeviceChoice>().FirstOrDefault(choice => id switch
                {
                    "RfFile" => choice.File,
                    "Domesday" => choice.Ddd != null,
                    "RtlSdr" => choice.Rtl is { Manufacturer: "RTLSDRBlog", Product: "Blog V4" },
                    _ => throw new ArgumentOutOfRangeException(nameof(id))
                });
            await Until(() => selector.IsEnabled && ChoiceForSource() != null, $"RF device selector: {id}");
            selector.SelectedItem = ChoiceForSource();
        }
        return trigger;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Descendants(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i))) yield return item;
    }

    private static void ChooseLayout(FrameworkElement workspace, string layout)
    {
        var bar = Part(workspace, "Toolbar");
        var strip = (FrameworkElement)bar.FindName("LayoutSegmentTrack");
        Press((Button)strip.FindName($"Layout{layout}Btn"));
    }

    private static void Press(ButtonBase button)
    {
        if (!button.IsEnabled || button.Visibility != Visibility.Visible)
            throw new InvalidOperationException($"Control unavailable: {button.Name}");
        button.GetType().GetMethod("OnClick", Members, Type.EmptyTypes)!.Invoke(button, null);
    }

    private static async Task<string> CheckDirectRfRecordingAsync(FrameworkElement page, FrameworkElement workspace, Button preview,
        Button record, long minimumSamples, bool ramp = false)
    {
        var type = workspace.GetType();
        object? Receiver() => type.GetField("receiver", Members)!.GetValue(workspace);
        await Until(() => preview.IsEnabled && record.IsEnabled, "idle RF receiver ready to record");
        var outputCard = Part(workspace, "ReceiverOutput");
        CheckDestination(outputCard, true);
        var previewName = ((TextBlock)Part(outputCard, "RecordingFilenamePreview")).Text;
        if (Receiver() != null) throw new InvalidOperationException("Idle receiver was already open.");
        Press(record);
        var clip = (CaptureRack.SignalCapture.RfReceiverClip)type.GetField("recording", Members)!.GetValue(workspace)!;
        await clip.Ready;
        await Until(() => clip.InputSamples >= minimumSamples, "standalone receiver samples");
        CheckDestination(Part(workspace, "ReceiverOutput"), false);
        var levels = (CaptureRack.SignalCapture.RfReceiverReadings)type.GetField("directReadings", Members)!.GetValue(workspace)!;
        if (levels.Latest is not { } measured || measured.Frames < minimumSamples || Receiver() != null || preview.IsEnabled)
            throw new InvalidDataException("The direct capture started a preview or lost the live measurement.");
        var clock = (DispatcherTimer)type.GetField("clock", Members)!.GetValue(workspace)!;
        long DisplayedSamples() => (type.GetField("latestMetrics", Members)!.GetValue(workspace) as
            CaptureRack.SignalCapture.RfMeasurement)?.Frames ?? 0;
        foreach (var tab in new[] { "QcModeButton", "OpenSettingsButton", "CaptureModeButton" })
        {
            if (tab == "OpenSettingsButton") Press((Button)Header(page).FindName(tab));
            else Navigate(page, tab);
            if (!clock.IsEnabled) throw new InvalidDataException($"RF measurement clock stopped on {tab} during direct recording.");
            long before = DisplayedSamples();
            await Until(() => DisplayedSamples() > before, $"RF measurements advance on {tab}");
            if (Receiver() != null || type.GetField("recording", Members)!.GetValue(workspace) != clip)
                throw new InvalidDataException("Navigation replaced the direct RF recording.");
        }
        Press(record);
        await Until(() => preview.IsEnabled && record.IsEnabled && Receiver() == null &&
            type.GetField("directReadings", Members)!.GetValue(workspace) == null, "return to idle after direct recording");
        CheckDestination(Part(workspace, "ReceiverOutput"), true);
        await clip.Completion;
        ClipFilenameCheck.Verify(previewName, clip.Path, rf: true);
        await WaitForRfReportAsync(page, clip);
        Navigate(page, "QcModeButton");
        var qcPanel = (UserControl)page.FindName("Reports");
        var list = (ListView)Part(qcPanel, "QcHistoryList");
        list.SelectedItem = list.Items.Cast<object>().Single(row =>
            (string?)row.GetType().GetProperty("FileName")!.GetValue(row) == Path.GetFileName(clip.Path));
        var action = (Button)Part(qcPanel, "RfRampFifoReportButton");
        var details = (TextBlock)Part(qcPanel, "RfRecordingDetails");
        await Until(() => action.Visibility == Visibility.Visible && Equals(action.Tag, ramp ? "rf-fifo" : "rf-source") &&
            details.Visibility == Visibility.Visible && details.Text.Contains(clip.Path, StringComparison.Ordinal),
            "selected receiver source report action");
        if (ramp && (!details.Text.Contains("VerifiedFileSamples", StringComparison.Ordinal) ||
            !details.Text.Contains(clip.Path + ".fifo.json", StringComparison.Ordinal) ||
            !ClipEntries(page).Any(row => Equals(row.GetType().GetProperty("FilePath")?.GetValue(row), clip.Path) &&
                Equals(row.GetType().GetProperty("TitleKey")?.GetValue(row), "QcPassed"))))
            throw new InvalidDataException("Missing ramp result, verification details or FIFO report.");
        Navigate(page, "CaptureModeButton");
        return clip.Path;
    }

    private static async Task ExerciseReceiverAsync(FrameworkElement page)
    {
        await ChooseSourceAsync(page, "RtlSdr");
        var workspace = (UserControl)page.FindName("RfContent");
        T Control<T>(string name) where T : FrameworkElement => RfPart<T>(workspace, name);
        var preview = Control<Button>("ReceiverPreview");
        var record = Control<Button>("RecordIq");
        var state = Control<TextBlock>("State");
        CaptureRack.SignalCapture.RfReceiverMonitor? Receiver() =>
            workspace.GetType().GetField("receiver", Members)!.GetValue(workspace) as CaptureRack.SignalCapture.RfReceiverMonitor;
        CaptureRack.SignalCapture.RfReceiverClip? Clip() =>
            workspace.GetType().GetField("recording", Members)!.GetValue(workspace) as CaptureRack.SignalCapture.RfReceiverClip;
        await Until(() => preview.IsEnabled && Control<Slider>("Vga").IsEnabled, "Blog V4 capabilities");
        var copy = (Button)Part(Part(workspace, "SourceCard"), "CopyDiagnosticsButton");
        if (copy.Visibility != Visibility.Visible) throw new InvalidDataException("Missing idle RTL device diagnostic action.");
        var frequency = Control<ComboBox>("FrequencyPreset");
        var mode = Control<ComboBox>("RtlMode");
        var format = Control<ComboBox>("Format");
        var rate = Control<ComboBox>("RatePreset");
        var banner = Control<Border>("RtlErrorBanner");
        var message = Control<TextBlock>("RtlSettingHint");
        var customRate = Control<NumberBox>("CustomRate");
        var customFrequency = Control<NumberBox>("Frequency");
        var ldf = Control<ComboBoxItem>("LdfFormat");
        if (ldf.IsEnabled || ldf.Visibility == Visibility.Visible) throw new InvalidDataException("LDF available for RTL.");
        frequency.SelectedIndex = frequency.Items.Count - 1;
        rate.SelectedIndex = rate.Items.Count - 1;
        customRate.Value = 900000;
        await Until(() => customFrequency.Visibility == Visibility.Visible && customRate.Visibility == Visibility.Visible &&
            banner.Visibility == Visibility.Visible && message.Text.Length > 0 && !preview.IsEnabled && !record.IsEnabled,
            "invalid custom rate shown in tuning card");
        var invalidRate = message.Text;
        rate.SelectedIndex = 1;
        frequency.SelectedIndex = 2;
        mode.SelectedIndex = 0;
        await Until(() => !preview.IsEnabled && !record.IsEnabled && customRate.Visibility == Visibility.Collapsed &&
            customFrequency.Visibility == Visibility.Collapsed && banner.Visibility == Visibility.Visible &&
            message.Text.Length > 0 && message.Text != invalidRate, "out-of-band Hi-Fi tuning blocks capture");
        mode.SelectedIndex = 1;
        await Until(() => preview.IsEnabled && banner.Visibility == Visibility.Collapsed && message.Text.Length == 0,
            "I/Q accepts the same tuner frequency");
        frequency.SelectedIndex = 0;
        format.SelectedIndex = 1;
        Control<TextBox>("IqFolder").Text = Evidence;
        var vga = Control<Slider>("Vga");
        if (!vga.IsEnabled || vga.Value != 8) throw new InvalidOperationException("Blog V4 VGA default unavailable.");
        var paths = new List<string>();
        var afterStop = new List<long>();
        var direct = await CheckDirectRfRecordingAsync(page, workspace, preview, record, 1_024_000);
        Press(preview);
        await Until(() => record.IsEnabled, "first I/Q samples: " + state.Text);
        if (frequency.IsEnabled || mode.IsEnabled || format.IsEnabled || rate.IsEnabled || customRate.IsEnabled ||
            customFrequency.IsEnabled || !vga.IsEnabled) throw new InvalidDataException("Live receiver tuning lock failed.");
        var live = Receiver()!;
        for (int i = 0; i < 2; i++)
        {
            Press(record);
            var clip = Clip()!;
            await clip.Ready;
            vga.Value = i == 0 ? 4 : 8;
            long start = live.Latest!.Frames;
            ChooseLayout(workspace, i == 0 ? "Scopes" : "Spectrum");
            await Until(() => live.Latest.Frames > start + 1_024_000, "one second of I/Q input");
            StudioWindowContract.CheckCaptureActions(workspace, true);
            if (i == 0 && Control<Microsoft.UI.Xaml.Shapes.Polyline>("TraceA").Points.Count < 4)
                throw new InvalidOperationException("No live I/Q waveform.");
            if (i == 1 && Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_RTL_FIXTURE") == "1")
                await Until(() => StudioWindowContract.ShowsRfCarrier(Control<Canvas>("InstrumentFft"), .75, iq: true),
                    "live half-scale positive quarter-rate I/Q carrier on the signed frequency axis");
            if (i == 1 && live.ReadSpectrum(null) == null) throw new InvalidOperationException("No live I/Q spectrum.");
            if (Receiver() != live || Control<ComboBox>("SourceKind").IsEnabled) throw new InvalidOperationException("Receiver identity changed.");
            Press(record);
            await clip.Completion;
            paths.Add(clip.Path);
            long stopped = live.Latest.Frames;
            await Until(() => record.IsEnabled && Clip() == null && live.Latest.Frames > stopped, "continued monitoring");
            // Completion precedes the final history notification. A visible pill can still have
            // zero bounds before layout, so wait for this clip's report, then assert the UI.
            await WaitForRfReportAsync(page, clip);
            StudioWindowContract.CheckCaptureActions(workspace, false);
            afterStop.Add(live.Latest.Frames - stopped);
        }
        Press(preview);
        await Until(() => Receiver() == null && preview.IsEnabled, "receiver stop");
        Press(preview);
        await Until(() => Receiver()?.Latest != null, "receiver reopen");
        Press(preview);
        await Until(() => Receiver() == null && preview.IsEnabled, "receiver close");
        await Until(() => ClipEntries(page).Count(row =>
            row.GetType().GetProperty("RfReport")?.GetValue(row) is CaptureRack.SignalCapture.RfClipReport report &&
            report.MediaPath != null && paths.Contains(report.MediaPath) && report.InputSamples > 0 &&
            report.InputSamples == report.WrittenSamples && report.Summary.Contains("Device-side loss unavailable")) == 2,
            "separate I/Q clip reports");
        var reports = paths.Select(path =>
        {
            var r = JsonSerializer.Deserialize<CaptureRack.SignalCapture.RtlIqReport>(File.ReadAllText(path + ".json"))!;
            if (r.Error != null || r.ReceivedIqPairs <= 0 || r.ReceivedIqPairs != r.AcceptedIqPairs ||
                r.AcceptedIqPairs != r.WrittenIqPairs || new FileInfo(path).Length != 2 * r.WrittenIqPairs ||
                r.QueueOverflows != 0 || r.DeviceDroppedIqPairs != null) throw new InvalidDataException(path);
            return r;
        }).ToArray();
        format.SelectedIndex = 0;
        var output = Part(workspace, "ReceiverOutput");
        var filename = (TextBlock)Part(output, "RecordingFilenamePreview");
        if (((FrameworkElement)format.Parent).Visibility != Visibility.Visible || !filename.Text.EndsWith("_IQ_1.024msps.flac"))
            throw new InvalidDataException($"I/Q format selector {format.SelectedIndex}, panel {((FrameworkElement)format.Parent).Visibility}, output '{filename.Text}'.");
        var iqFlacDirect = await CheckDirectRfRecordingAsync(page, workspace, preview, record, 1_024_000);
        Press(preview);
        await Until(() => record.IsEnabled && Receiver()?.Latest != null, "I/Q FLAC receiver ready");
        Press(record);
        var attachedFlac = Clip()!;
        await attachedFlac.Ready;
        ClipFilenameCheck.Verify(filename.Text, attachedFlac.Path, rf: true);
        await Until(() => attachedFlac.InputSamples > 262_144, "I/Q FLAC recording from preview");
        Press(record);
        await attachedFlac.Completion;
        Press(preview);
        await Until(() => Receiver() == null && preview.IsEnabled, "I/Q FLAC receiver closed");
        var iqFlac = new[] { iqFlacDirect, attachedFlac.Path };
        var hifi = await ExerciseRtlHifiAsync(workspace, page);
        File.WriteAllText(Path.Combine(Evidence, "rtl-window.json"), JsonSerializer.Serialize(new { paths, reports, afterStop, hifi, direct, iqFlac }));
    }

    private static async Task ExerciseDomesdayAsync(FrameworkElement page)
    {
        await ChooseSourceAsync(page, "Domesday");
        var workspace = (UserControl)page.FindName("RfContent");
        T Control<T>(string name) where T : FrameworkElement => RfPart<T>(workspace, name);
        T? Field<T>(string name) where T : class => workspace.GetType().GetField(name, Members)!.GetValue(workspace) as T;
        var preview = Control<Button>("ReceiverPreview");
        var record = Control<Button>("RecordIq");
        var decoderSession = Field<object>("decoders")!;
        var currentDecoder = decoderSession.GetType().GetProperty("Current", Members)!;
        object? ActiveDecoder() => currentDecoder.GetValue(decoderSession);
        await Until(() => preview.IsEnabled && Control<TextBlock>("State").Text.Contains("3.2.0"), "Domesday 3.2 probe");
        var card = Part(workspace, "SourceCard");
        if (Part(card, "CopyDiagnosticsButton").Visibility != Visibility.Visible)
            throw new InvalidDataException("Missing idle Domesday device diagnostic action.");
        StudioWindowContract.CheckRfDeviceScan(card, false, "Refresh devices", "Device", "Copy diagnostics");
        Press((Button)Part(card, "RefreshButton"));
        StudioWindowContract.CheckRfDeviceScan(card, true, "Scanning RF devices…", "Device", "Copy diagnostics");
        await Until(() => preview.IsEnabled && !((ProgressRing)Part(card, "RefreshRing")).IsActive, "completed receiver scan");
        StudioWindowContract.CheckRfDeviceScan(card, false, "Refresh devices", "Device", "Copy diagnostics");
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CAPTURERACK_DOMESDAY_LIBUSB") != null)
        {
            Press((Button)Part(card, "CopyDiagnosticsButton"));
            var glyph = (FontIcon)Part(card, "CopyDiagnosticsIcon");
            if (glyph.Glyph != "\uE73E") throw new InvalidDataException("Missing RF copy confirmation.");
            var device = (CaptureRack.SignalCapture.RfDeviceChoice)((ComboBox)Part(card, "DeviceBox")).SelectedItem;
            await ReadClipboardAsync(text => text.Split(Environment.NewLine)[0] == $"Source: {device.Label}");
            await Until(() => glyph.Glyph == "\uE8C8", "RF copy confirmation reset");
        }
        var destination = Path.Combine(Evidence, "new", "clips");
        Control<TextBox>("IqFolder").Text = destination;
        await Until(() => Control<TextBlock>("CapacityStatus").Text.Contains("GiB"), "recording capacity");
        var ldf = Control<ComboBoxItem>("LdfFormat");
        if (!ldf.IsEnabled || ldf.Visibility != Visibility.Visible) throw new InvalidDataException("Missing Domesday LDF format.");
        var rate = Control<ComboBox>("DddRate");
        rate.SelectedIndex = 2;
        await Until(() => StudioWindowContract.RfChipValues(workspace).FirstOrDefault() == "10 MSPS", "configured 10 MSPS output before preview");
        await StudioWindowContract.CheckRfInputRateAsync(workspace, "20", Until);
        var family = Control<ComboBox>("Family");
        if (!family.IsEnabled || family.Items.Count != 5)
            throw new InvalidDataException("Idle Domesday must offer video decoding before opening USB.");
        family.SelectedItem = "VHS";
        Control<ComboBox>("Standard").SelectedItem = "PAL";
        void CheckIdleDecoder(int expectedRate)
        {
            var mode = Field<object>("selectedMode") ?? throw new InvalidDataException("No idle decoder mode.");
            var options = mode.GetType().GetProperty("Options", Members)!.GetValue(mode)!;
            if (family.SelectedItem as string != "VHS" || Control<ComboBox>("Standard").SelectedItem as string != "PAL" ||
                (int)options.GetType().GetProperty("InputSampleRateHz", Members)!.GetValue(options)! != expectedRate ||
                ActiveDecoder() != null || Field<object>("receiver") != null)
                throw new InvalidDataException("Idle decoder selection lost or started a receiver.");
        }
        CheckIdleDecoder(20_000_000);
        rate.SelectedIndex = 0;
        await Until(() => StudioWindowContract.RfChipValues(workspace).FirstOrDefault() == "40 MSPS", "restored 40 MSPS output");
        CheckIdleDecoder(40_000_000);
        Control<CheckBox>("TestRamp").IsChecked = true;
        var output = Part(workspace, "ReceiverOutput");
        CheckStorageMeters(output, Part(workspace, "StatusFooter"), destination, true);
        ((TextBox)Part(output, "RecordingLabelBox")).Text = "Side:03";
        await Until(() => ((TextBlock)Part(output, "RecordingFilenamePreview")).Text ==
            "Side_03_CaptureRack_YYYYMMDD_HHmmss_TestData_DdD_40.000msps.flac", "labeled RF filename preview");
        if (Directory.Exists(destination)) throw new InvalidDataException("RF folder created before recording.");
        var direct = await CheckDirectRfRecordingAsync(page, workspace, preview, record, 40_000_000, ramp: true);
        if (Path.GetDirectoryName(direct) != destination) throw new InvalidDataException("Unexpected RF output path.");
        Press(preview);
        await Until(() =>
        {
            if (Field<CaptureRack.SignalCapture.RfReceiverMonitor>("receiver") == null)
                throw new InvalidOperationException("Domesday preview stopped: " + Control<TextBlock>("State").Text);
            return record.IsEnabled;
        }, "first ADC measurements");
        var receiver = Field<CaptureRack.SignalCapture.RfReceiverMonitor>("receiver")!;
        if (family.SelectedItem as string != "VHS" || Control<ComboBox>("Standard").SelectedItem as string != "PAL")
            throw new InvalidDataException("Receiver startup discarded the idle VHS/PAL selection.");
        if (Control<ComboBox>("Profile").SelectedIndex != 0 || ActiveDecoder() == null) throw new InvalidOperationException("Live RF decoder did not start.");
        var clips = new List<CaptureRack.SignalCapture.RfReceiverClip>();
        var afterStop = new List<long>();
        bool overlap = false;
        foreach (int index in new[] { 0, 1 })
        {
            Press(record);
            var clip = Field<CaptureRack.SignalCapture.RfReceiverClip>("recording")!;
            await clip.Ready;
            ClipFilenameCheck.Verify(((TextBlock)Part(output, "RecordingFilenamePreview")).Text, clip.Path, rf: true);
            if (index == 1) overlap = !clips[0].Completion.IsCompleted;
            clips.Add(clip);
            ChooseLayout(workspace, "Split");
            Control<ComboBox>("SignalPlane").SelectedIndex = (int)(index == 0 ? RfScopeSignal.Input : RfScopeSignal.Spectrum);
            var beforeTuning = ActiveDecoder()!;
            var measure = beforeTuning.GetType().GetProperty("MeasureSwitch", Members)!;
            var plane = Control<ComboBox>("SignalPlane");
            int originalPlane = plane.SelectedIndex;
            foreach (int target in new[] { (int)RfScopeSignal.HeadSwitch, originalPlane, (int)RfScopeSignal.HeadSwitch, originalPlane })
            {
                plane.SelectedIndex = target;
                if (!ReferenceEquals(beforeTuning, ActiveDecoder()) ||
                    (bool)measure.GetValue(beforeTuning)! != (target == (int)RfScopeSignal.HeadSwitch))
                    throw new InvalidOperationException("The live head-switch measurement did not follow the selected scope on the current decoder.");
            }
            var threads = Control<NumberBox>("Threads");
            threads.Value = threads.Value == 1 ? 2 : 1;
            var afterTuning = ActiveDecoder();
            if (afterTuning == null || ReferenceEquals(beforeTuning, afterTuning))
                throw new InvalidOperationException("Changing the thread budget did not replace the live decoder.");
            Control<ComboBox>("Aspect").SelectedIndex = index + 1;
            if (!ReferenceEquals(afterTuning, ActiveDecoder()))
                throw new InvalidOperationException("Changing the display aspect replaced the live decoder.");
            long start = receiver.Latest!.Frames;
            await Until(() => receiver.Latest.Frames > start + 40_000_000 && receiver.Latest.Fifo != null, "ADC and FIFO");
            await Until(() => index == 0 ? Control<Microsoft.UI.Xaml.Shapes.Polyline>("TraceA").Points.Count > 0 :
                receiver.ReadSpectrum(null) != null, index == 0 ? "live ADC waveform" : "live ADC spectrum");
            if (Field<CaptureRack.SignalCapture.RfReceiverMonitor>("receiver") != receiver)
                throw new InvalidOperationException("Layout change reopened the receiver during recording.");
            StudioWindowContract.CheckCaptureActions(workspace, true);
            string status = Control<TextBlock>("ClipStatus").Text;
            if (!status.Contains(Path.GetFileName(clip.Path)) || !status.Contains("Recording") || clip.InputSamples <= 0)
                throw new InvalidOperationException($"Current clip status: {status}");
            Press(record);
            long stopped = receiver.Latest.Frames;
            await Until(() => Field<CaptureRack.SignalCapture.RfReceiverClip>("recording") == null &&
                record.IsEnabled && receiver.Latest.Frames > stopped, "continued preview after stop");
            afterStop.Add(receiver.Latest.Frames - stopped);
        }
        foreach (var clip in clips) await clip.Completion;
        await Until(() => ClipEntries(page).Count(row =>
            row.GetType().GetProperty("RfReport")?.GetValue(row) is CaptureRack.SignalCapture.RfClipReport report &&
            clips.Any(c => c.Path == report.MediaPath && c.InputSamples == report.InputSamples && report.InputSamples == report.WrittenSamples)
            && report.Summary.Contains("ramp verified")) == 2, "two independent QC history entries");
        if (!overlap) throw new InvalidOperationException("The second clip did not overlap first-clip verification.");
        Press(preview);
        await Until(() => Control<ComboBox>("SourceKind").IsEnabled, "release receiver");
        Control<ComboBox>("DddRate").SelectedIndex = 2;
        Control<ComboBox>("Format").SelectedIndex = 2;
        Control<ComboBox>("Sw401").SelectedIndex = 1;
        File.WriteAllText(Path.Combine(Evidence, "ddd-window.json"), JsonSerializer.Serialize(new
        {
            paths = clips.Select(c => c.Path), afterStop, overlap, direct
        }));
    }

    private static async Task CheckRfReceiverRestoreAsync(FrameworkElement page, string phase)
    {
        var rf = (UserControl)page.FindName("RfContent");
        var picker = RfPart<ComboBox>(rf, "SourceKind");
        var type = rf.GetType();
        await Until(() => (bool)type.GetField("scanned", Members)!.GetValue(rf)! &&
            !(bool)type.GetField("discovering", Members)!.GetValue(rf)!, "saved RF module and completed discovery");
        var chosen = (CaptureRack.SignalCapture.RfDeviceChoice)picker.SelectedItem;
        if (rf.Visibility != Visibility.Visible || type.GetField("receiver", Members)!.GetValue(rf) != null)
            throw new InvalidDataException("Restoring the RF module did not leave it idle.");
        if (phase == "returned")
        {
            if (chosen.Ddd == null || chosen.Probe == null)
                throw new InvalidDataException("The returning receiver was not reselected.");
            var request = (CaptureRack.SignalCapture.RfRecording)type.GetProperty("SelectedRecording", Members)!.GetValue(rf)!;
            if (request.Rate != 10_000_000 || request.Format != CaptureRack.SignalCapture.RfFileFormat.Ldf ||
                !request.TestRamp || request.Sw401 == null)
                throw new InvalidDataException($"Restored Domesday capture request: {request}");
            picker.SelectedItem = picker.Items.OfType<CaptureRack.SignalCapture.RfDeviceChoice>().Single(d => d.File);
        }
        else if (phase == "absent" ? chosen.Ddd != null : !chosen.File)
            throw new InvalidDataException($"Unexpected device in {phase}: {chosen.Key}");
        File.WriteAllText(Path.Combine(Evidence, $"restore-{phase}.json"), JsonSerializer.Serialize(new { chosen.Key }));
    }

    private static async Task CheckLegacyRfProfileAsync(FrameworkElement page)
    {
        var rf = (UserControl)page.FindName("RfContent");
        T Control<T>(string name) where T : FrameworkElement => RfPart<T>(rf, name);
        var type = rf.GetType();
        await Until(() => (bool)type.GetField("scanned", Members)!.GetValue(rf)! &&
            !(bool)type.GetField("discovering", Members)!.GetValue(rf)!, "saved file source");
        var rtl = new CaptureRack.SignalCapture.RtlSdrDevice(0, "fixture", null, null, null);
        var tuning = Part(rf, "Tuning");
        var selection = tuning.GetType().GetProperty("Selection", Members)!.GetValue(tuning)!;
        var device = new CaptureRack.SignalCapture.RfDeviceChoice("rtl", "fixture", null, rtl, true);
        var request = (CaptureRack.SignalCapture.RfRecording)selection.GetType().GetMethod("Recording", Members)!.Invoke(selection, [device])!;
        if (request.Frequency != 1_600_000 || request.RtlSampleRate != 1_150_000 || request.RealRf ||
            Control<Slider>("Vga").Value != 4 ||
            Control<ComboBox>("FrequencyPreset").SelectedIndex != Control<ComboBox>("FrequencyPreset").Items.Count - 1)
            throw new InvalidDataException($"Restored custom RTL tune: {request}");
        string file = Path.Combine(Evidence, "profile_40.000msps.s16");
        await File.WriteAllBytesAsync(file, new byte[65536]);
        async Task Open(string path)
        {
            Func<Task<string?>> choose = () => Task.FromResult<string?>(path);
            await (Task)type.GetMethod("OpenAsync", Members)!.Invoke(rf, [choose])!;
        }

        var footer = Part(rf, "StatusFooter");
        var bar = (InfoBar)Part(footer, "SignalStatus");
        var details = (Button)Part(footer, "StatusDetailsButton");
        var title = (TextBlock)Part(footer, "StatusTitleText");
        void CheckFooter(InfoBarSeverity severity, string message)
        {
            if (bar.Severity != severity || bar.Message != message || string.IsNullOrWhiteSpace(title.Text) ||
                bar.Title != title.Text || Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(details) != title.Text ||
                !Equals(ToolTipService.GetToolTip(details), message))
                throw new InvalidDataException($"RF footer: {bar.Severity} / {title.Text} / {bar.Title} / {bar.Message}");
        }
        string broken = Path.Combine(Evidence, "incomplete.s16");
        await File.WriteAllBytesAsync(broken, [0]);
        await Open(broken);
        CheckFooter(InfoBarSeverity.Error, "Incomplete RF sample file.");
        await Open(file);
        CheckFooter(InfoBarSeverity.Informational, file);
        await Open(broken);
        CheckFooter(InfoBarSeverity.Error, "Incomplete RF sample file.");
        if (Control<TextBlock>("PlaybackPath").Text != file)
            throw new InvalidDataException("Failed replacement detached the previous file.");
        await Open(file);
        CheckFooter(InfoBarSeverity.Informational, file);
        var selected = type.GetField("selectedMode", Members)!.GetValue(rf) ?? throw new InvalidDataException("Restored decoder unavailable");
        var options = (VHSDecode.Preview.RealtimePreviewOptions)selected.GetType().GetProperty("Options")!.GetValue(selected)!;
        var result = new { format = options.SourceFormat.ToString(), standard = options.Standard.ToString(),
            audio = options.AudioTrack.ToString(), beta = options.BetamaxProfile.ToString(), threads = options.DecodeThreads,
            field = Control<ComboBox>("FieldView").SelectedIndex, raster = Control<ComboBox>("Raster").SelectedIndex };
        File.WriteAllText(Path.Combine(Evidence, "restore-rf-profile.json"), JsonSerializer.Serialize(result));
    }

    private static async Task CheckUnreadableSettingsAsync(FrameworkElement page, bool recover)
    {
        var monitor = (FrameworkElement)page.FindName("MonitorContent");
        var destination = Part(monitor, "OutputCard");
        var label = (TextBox)Part(destination, "RecordingLabelBox");
        if (label.Text != "" || ((TextBox)Part(destination, "OutputPath")).Text != "")
            throw new InvalidDataException("Unreadable profile did not restore the default destination.");
        Press((Button)Header(page).FindName("OpenSettingsButton"));
        var panel = (FrameworkElement)page.FindName("SettingsPage");
        var notice = (InfoBar)Part(panel, "SettingsNotice");
        var text = new System.Resources.ResourceManager("CaptureRack.Studio.Labels", page.GetType().Assembly);
        var title = text.GetString("ReadError", System.Globalization.CultureInfo.GetCultureInfo(
            CaptureRack.Core.Settings.SettingsLanguage.Resolve(null, System.Globalization.CultureInfo.CurrentUICulture.Name)));
        await Until(() => notice.IsOpen && notice.Title == title && !string.IsNullOrWhiteSpace(notice.Message),
            "show profile read error in the current language");
        string detail = notice.Message;
        Press((Button)Part(panel, "BackButton"));
        if (StudioWindowContract.FindVisible(monitor, "InspectorPanel") == null)
            Press((Button)Header(page).FindName("ToggleInspectorButton"));
        await Until(() => StudioWindowContract.FindVisible(monitor, "InspectorNoticeText") is TextBlock t && t.Text == detail,
            "display unchanged read failure in the capture inspector");
        if (recover)
        {
            label.Text = "Recovered settings";
            await Until(() => notice.Title != title, "clear read failure after publishing an operator edit");
        }
        File.WriteAllText(Path.Combine(Evidence, "read.json"), JsonSerializer.Serialize(new { title, detail, label = label.Text }));
    }

    private static void CheckStorageMeters(FrameworkElement output, FrameworkElement footer, string folder, bool measured)
    {
        var inspector = (ProgressBar)Part(output, "InspectorStorageBar");
        var bar = (ProgressBar)Part(footer, "FooterStorageBar");
        var caption = (TextBlock)Part(output, "InspectorStorageStatus");
        var status = (TextBlock)Part(footer, "StorageStatus");
        if (string.IsNullOrWhiteSpace(caption.Text) || string.IsNullOrWhiteSpace(status.Text) ||
            ToolTipService.GetToolTip(Part(footer, "FooterStorageButton")) as string !=
                (folder.Length == 0 ? caption.Text : $"{folder}\n{caption.Text}") ||
            inspector.Visibility != bar.Visibility || (bar.Visibility == Visibility.Visible) != measured ||
            (measured && (inspector.Value != bar.Value || inspector.Value is < 0 or > 100)) ||
            (!measured && caption.Text != status.Text))
            throw new InvalidDataException($"Storage display for {folder}: {caption.Text}, {status.Text}, {bar.Visibility}, {bar.Value}");
    }

    private static async Task CheckSettingsWriteFailureAsync(FrameworkElement page)
    {
        var prefs = Path.Combine(Evidence, "settings.json");
        if (Path.GetFullPath(Environment.GetEnvironmentVariable("CAPTURERACK_UNO_PREFERENCES")!) !=
            Path.GetFullPath(prefs) || !Directory.Exists(prefs))
            throw new InvalidDataException("Missing isolated settings write obstacle.");
        Press((Button)Header(page).FindName("OpenSettingsButton"));
        var panel = (FrameworkElement)page.FindName("SettingsPage");
        var language = (ComboBox)Part(panel, "LanguagePicker");
        var theme = (ComboBox)Part(panel, "ThemePicker");
        var notice = (InfoBar)Part(panel, "SettingsNotice");
        language.SelectedItem = language.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, "en"));
        theme.SelectedIndex = theme.SelectedIndex == 1 ? 2 : 1;
        await Until(() => panel.Visibility == Visibility.Visible && notice.IsOpen &&
            notice.Title == "Could not save settings" && !string.IsNullOrWhiteSpace(notice.Message),
            "display settings write failure");
        string title = notice.Title;
        language.SelectedItem = language.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, "zh-Hans"));
        await Until(() => notice.IsOpen && notice.Title == "无法保存设置", "relocalize the outstanding settings error");
        string translatedTitle = notice.Title;
        string detail = notice.Message;
        Press((Button)Part(panel, "BackButton"));
        var monitor = (FrameworkElement)page.FindName("MonitorContent");
        var rf = (FrameworkElement)page.FindName("RfContent");
        if (StudioWindowContract.FindVisible(monitor, "InspectorPanel") == null)
            Press((Button)Header(page).FindName("ToggleInspectorButton"));
        static async Task<object> ReadWarningAsync(FrameworkElement root, string expected)
        {
            object? warning = null;
            await Until(() => StudioWindowContract.FindVisible(root, "InspectorPanel") != null &&
                (warning = StudioWindowContract.TryReadInspectorWarning(root, expected)) != null,
                "render inspector warning text, icon and border: " + expected);
            return warning!;
        }
        var monitorWarning = await ReadWarningAsync(monitor, detail);
        await ChooseSourceAsync(page, "RfFile");
        var rfWarning = await ReadWarningAsync(rf, detail);
        Press((Button)Header(page).FindName("OpenSettingsButton"));
        Directory.Move(prefs, Path.Combine(Evidence, "obstacle"));
        theme.SelectedIndex = theme.SelectedIndex == 1 ? 2 : 1;
        string? lastStatus = null;
        await Until(() =>
        {
            bool saved = File.Exists(prefs);
            bool loading = page.GetType().GetField("loadingDevices", Members)!.GetValue(page) is true;
            var status = $"saved={saved}, loading={loading}, open={notice.IsOpen}, title={notice.Title}, message={notice.Message}";
            if (status != lastStatus) Console.WriteLine(lastStatus = status);
            return saved && !loading && (!notice.IsOpen || notice.Title != translatedTitle);
        }, "recover from settings write failure");
        if (notice.IsOpen && notice.Title != "监听输出设备")
            throw new InvalidDataException($"Unexpected warning after settings recovery: {notice.Title}: {notice.Message}");
        string? remainingWarning = notice.IsOpen ? notice.Message : null;
        if (notice.IsOpen && (string.IsNullOrWhiteSpace(remainingWarning) || remainingWarning == detail))
            throw new InvalidDataException("The monitor output warning did not identify its own failure.");
        async Task CheckRecoveredInspectorAsync(FrameworkElement root)
        {
            if (remainingWarning != null)
                await ReadWarningAsync(root, remainingWarning);
            else
                await Until(() => StudioWindowContract.FindVisible(root, "InspectorPanel") != null &&
                    StudioWindowContract.FindVisible(root, "InspectorNotice") == null, "clear the recovered inspector warning");
        }
        Press((Button)Part(panel, "BackButton"));
        await CheckRecoveredInspectorAsync(rf);
        await ChooseSourceAsync(page, "TestSignal");
        await CheckRecoveredInspectorAsync(monitor);
        File.WriteAllText(Path.Combine(Evidence, "recovery.json"), JsonSerializer.Serialize(new
        {
            title, translatedTitle, monitorWarning, rfWarning, remainingWarning, theme = ((ComboBoxItem)theme.SelectedItem).Tag
        }));
    }

    private static async Task CheckCaptureRestoreAsync(FrameworkElement page, string phase)
    {
        var monitor = (FrameworkElement)page.FindName("MonitorContent");
        var rf = (FrameworkElement)page.FindName("RfContent");
        var card = Part(monitor, "OutputCard");
        var rfCard = Part(rf, "ReceiverOutput");
        var folder = (TextBox)Part(card, "OutputPath");
        var label = (TextBox)Part(card, "RecordingLabelBox");
        var rfFolder = (TextBox)Part(rfCard, "OutputPath");
        var rfLabel = (TextBox)Part(rfCard, "RecordingLabelBox");
        var scenario = (ComboBox)Part(monitor, "Scenario");
        var target = Path.Combine(Evidence, "磁带 A");
        if (phase == "save")
        {
            if (monitor.Visibility != Visibility.Visible || scenario.SelectedIndex != 0 || folder.Text != "" || label.Text != "")
                throw new InvalidDataException("First launch did not use the existing idle defaults.");
            StudioWindowContract.CheckEncodingRestart(card, save: true);
            scenario.SelectedIndex = 2;
            folder.Text = target;
            await ChooseSourceAsync(page, "RfFile");
            await Until(() => rfFolder.Text == target, "share output folder with RF");
            rfLabel.Text = "卷 2";
            await Until(() => label.Text == rfLabel.Text, "share RF reel label with camera recordings");
        }
        else if (phase == "fallback")
        {
            if (monitor.Visibility != Visibility.Visible || rf.Visibility == Visibility.Visible || scenario.SelectedIndex != 0 ||
                folder.Text != target || label.Text != "卷 2" ||
                monitor.GetType().GetField("session", Members)!.GetValue(monitor) != null)
                throw new InvalidDataException("An unavailable saved source or retired scenario did not fall back to idle test signal.");
            folder.Text = "";
            label.Text = "";
            await Until(() => rfFolder.Text == "" && rfLabel.Text == "", "clear both recording destinations");
        }
        else
        {
            if (rf.Visibility != Visibility.Visible || monitor.Visibility == Visibility.Visible ||
                rfFolder.Text != target || rfLabel.Text != "卷 2" || scenario.SelectedIndex != 2 ||
                monitor.GetType().GetField("session", Members)!.GetValue(monitor) != null ||
                rf.GetType().GetField("receiver", Members)!.GetValue(rf) != null)
                throw new InvalidDataException($"Cold restore: RF={rf.Visibility}, folder={rfFolder.Text}, label={rfLabel.Text}, scenario={scenario.SelectedIndex}");
            await ChooseSourceAsync(page, "TestSignal");
            StudioWindowContract.CheckEncodingRestart(card, save: false);
            if (folder.Text != target || label.Text != "卷 2" || !scenario.IsEnabled)
                throw new InvalidDataException("Changing source lost the restored destination.");
        }
        File.WriteAllText(Path.Combine(Evidence, $"restore-{phase}.json"), JsonSerializer.Serialize(new { folder = folder.Text, label = label.Text, scenario = scenario.SelectedIndex }));
    }

    private static async Task ExerciseAsync(Window window)
    {
        try
        {
            var page = (FrameworkElement)window.Content!;
            await Until(() => page.ActualHeight > 0, "initial layout");
            StudioWindowContract.CheckRootShortcuts(page, hasSettingsBack: true);
            Navigate(page, "CaptureModeButton");
            if (Environment.GetEnvironmentVariable("CAPTURERACK_CLOSE_QC_FILE") is { } closeFile)
            {
                _ = (Task)page.GetType().GetMethod("CheckFileAsync", Members)!.Invoke(page, [closeFile])!;
                if (!(bool)page.GetType().GetProperty("NeedsDeferredClose", Members)!.GetValue(page)!)
                    throw new InvalidOperationException("An active file check did not defer close.");
                return; // Exercise the ordinary Window.Close path, including a synchronous Closed event.
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_RESTORE") is { } restorePhase)
            {
                if (restorePhase == "rf-profile") await CheckLegacyRfProfileAsync(page);
                else if (restorePhase is "read-failure" or "read-recovery")
                    await CheckUnreadableSettingsAsync(page, restorePhase == "read-recovery");
                else if (restorePhase == "write-failure") await CheckSettingsWriteFailureAsync(page);
                else await CheckCaptureRestoreAsync(page, restorePhase);
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_DECKLINK_DEVICE") is { } deviceName)
            {
                if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_DECKLINK") is { } fixture)
                {
                    var handle = LoadDeckLinkFixture(fixture);
                    var lockedMode = System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer<SetCatalog>(
                        System.Runtime.InteropServices.NativeLibrary.GetExport(handle, "fixture_idle_mode"));
                    lockedMode(0x70616c70); // The named card has a routed PAL progressive signal.
                }
                await CheckNamedDeckLinkAsync(page, deviceName);
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_DECKLINK") is { } sdkFixture)
            {
                await ExerciseDeckLinkAsync(page, sdkFixture);
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_AVCAMERA") != null)
            {
                await ExerciseAvCameraAsync(page);
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_V4L2") is { } v4l2)
            {
                await ExerciseV4l2Async(page, v4l2);
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_FIREWIRE") == "1")
            {
                await ExerciseFireWireAsync(page);
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_CAMERA_DEVICE") is { Length: > 0 } cameraName)
            {
                await ExerciseCameraAsync(page, cameraName);
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_CAPTURE_LAYOUT") == "1")
            {
                await StudioWindowContract.CaptureWorkspaceAsync(window, page, Evidence, "test-signal", Press);
                if (Environment.GetEnvironmentVariable("CAPTURERACK_CAPTURE_LANGUAGE") == "zh-Hans")
                    await CheckFullscreenSignalAsync(page);
                await ChooseSourceAsync(page, "RfFile");
                await StudioWindowContract.CaptureWorkspaceAsync(window, page, Evidence, "rf-file", Press);
                await ChooseSourceAsync(page, "Domesday");
                await StudioWindowContract.CaptureWorkspaceAsync(window, page, Evidence, "rf-receiver", Press);
                var header = Header(page);
                var rack = (ItemsControl)header.FindName("SourceRackList");
                var opener = (Button)header.FindName("QuickSourceButton");
                var cameraId = OperatingSystem.IsLinux() ? "linux.v4l2" :
                    OperatingSystem.IsMacOS() ? "macos.avfoundation" : "windows.directshow";
                foreach (var id in new[] { "blackmagic.decklink", cameraId, "windows.firewire", "windows.audio" })
                {
                    opener.Flyout.ShowAt(opener);
                    Button? Row() => Descendants(rack).OfType<Button>().FirstOrDefault(b => Equals(b.Tag, id));
                    await Until(() => Row() != null, "source information " + id);
                    Press(Row()!);
                    if (id == cameraId || id == "windows.firewire" && (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64))
                    {
                        await Until(() => StudioWindowContract.FindVisible(page, "DevicePicker") is ComboBox, "camera device inspector");
                        await ChooseSourceAsync(page, "TestSignal");
                        continue;
                    }
                    await Until(() => StudioWindowContract.FindVisible(page, "BackendTitle") is TextBlock title &&
                        title.Text == ((TextBlock)header.FindName("ConfigurationSummary")).Text, "shared source information");
                    await StudioWindowContract.CheckUnavailableSourceAsync(page, Press);
                    Press((Button)StudioWindowContract.FindVisible(page, "SwitchToDeckLinkButton")!);
                }
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_RF_DECODE") is "1" or "seek")
            {
                await ExerciseDecodedFileAsync(page);
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_DDD_RESTORE") is { } phase)
            {
                await CheckRfReceiverRestoreAsync(page, phase);
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_DDD") == "1")
            {
                await ExerciseDomesdayAsync(page);
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_RTL") == "1")
            {
                await ExerciseReceiverAsync(page);
                return;
            }
            await CheckStudioSettingsAndReportsAsync(window, page);
            if (Environment.GetEnvironmentVariable("CAPTURERACK_SETTINGS_CHECK") == "1") return;
            var shortcutMethod = page.GetType().GetMethod("RunStudioShortcut", Members)!;
            bool InvokeWindowKey(StudioShortcut key) => shortcutMethod.Invoke(page, [key]) is true;
            await StudioWindowContract.CheckInspectorKeysAsync(page, InvokeWindowKey, Until);
            var workspace = (UserControl)page.FindName("MonitorContent");
            T Control<T>(string name) where T : FrameworkElement => (T)(name is "PreviewButton" or "RecordButton"
                ? Part(workspace, "CaptureCommands").FindName(name == "PreviewButton" ? "StartButton" : name)
                : Part(workspace, name));
            T? Field<T>(string name) where T : class =>
                workspace.GetType().GetField(name, Members)!.GetValue(workspace) as T;
            TestSignalRecording? Recording() => Field<RecordingSession<TestSignalRecording>>("testClips")!.Active;
            T FlyoutControl<T>(string name) => (T)workspace.GetType().GetProperty(name, Members)!.GetValue(workspace)!;
            void Button(string name) => Press(Control<ButtonBase>(name));
            var format = Control<ComboBox>("RecordingFormat");
            if (format.SelectedIndex != 0) throw new InvalidOperationException("Raw MOV must be the startup format.");
            format.SelectedIndex = 1;
            var track = FlyoutControl<ComboBox>("AudioCodec");
            int defaultTrack = track.SelectedIndex;
            if (track.SelectedItem is not ComboBoxItem { Tag: "Flac8" })
                throw new InvalidDataException("The fresh software profile did not select FLAC 8.");
            track.SelectedIndex = 3;
            var scenario = Control<ComboBox>("Scenario");
            scenario.SelectedIndex = 2;
            if (track.SelectedIndex != 0 || ((ComboBoxItem)track.Items[3]).IsEnabled)
                throw new InvalidOperationException("Eight-channel MP2 did not fall back to PCM.");
            scenario.SelectedIndex = 0;
            if (track.SelectedIndex != 3 || !((ComboBoxItem)track.Items[3]).IsEnabled)
                throw new InvalidOperationException("Stereo MP2 preference did not return.");
            track.SelectedIndex = defaultTrack;
            scenario.SelectedIndex = 2;
            format.SelectedIndex = 1;
            var outputCard = Part(workspace, "OutputCard");
            CheckDestination(outputCard, true);
            await StudioWindowContract.CheckEncodingPresetsAsync(outputCard, Press, Until);
            var storageFooter = Part(workspace, "StatusFooter");
            var capacityFolder = Control<TextBox>("OutputDirectory");
            foreach (var unusable in new[] { Path.Combine(Evidence, "volume-file"), "", "relative" })
            {
                if (Path.IsPathFullyQualified(unusable)) File.WriteAllText(unusable, "not a directory");
                capacityFolder.Text = unusable;
                string expected = unusable.Length == 0 ? "Choose an output folder to see available space." : "Output folder unavailable";
                await Until(() => ((TextBlock)Part(outputCard, "InspectorStorageStatus")).Text == expected, "unavailable recording capacity");
                CheckStorageMeters(outputCard, storageFooter, unusable, false);
            }
            Control<TextBox>("OutputDirectory").Text = Evidence;
            await Until(() => Control<TextBlock>("CapacityText").Text.Contains("GiB"), "recording volume capacity");
            CheckStorageMeters(outputCard, storageFooter, Evidence, true);
            StudioWindowContract.CheckCommandHint(Part(workspace, "CaptureCommands"), "RecordButton",
                "Start preview to check the input before recording.");
            var qcPanel = (UserControl)page.FindName("Reports");
            var checkButton = (Button)Part(qcPanel, "CheckFileButton");
            var recoverButton = (Button)Part(qcPanel, "RecoverMkvButton");
            var latePath = Path.Combine(Evidence, "late-picker.mov");
            File.Copy(Path.Combine(Evidence, "fixtures", "clean.mov"), latePath);
            var lateFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(latePath);
            var picker = new TaskCompletionSource<Windows.Storage.StorageFile?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<Task<Windows.Storage.StorageFile?>> delayedPick = () => picker.Task;
            var open = page.GetType().GetMethod("OpenQcFileAsync", Members)!;
            var delayed = (Task)open.Invoke(page, [delayedPick])!;
            if (delayed.IsCompleted || checkButton.IsEnabled || recoverButton.IsEnabled)
                throw new InvalidDataException("The pending file picker did not reserve manual QC.");
            Func<Task<Windows.Storage.StorageFile?>> duplicate = () => throw new InvalidOperationException("A second picker opened.");
            await (Task)open.Invoke(page, [duplicate])!;
            Button("PreviewButton");
            ChooseLayout(workspace, "Split");
            var record = Control<Button>("RecordButton");
            int Frame() => Convert.ToInt32(Field<CaptureRack.DeckLink.PreviewFrame>("frame")?.SourceTag ?? -1);
            await Until(() => record.IsEnabled && Frame() >= 0, "first multi-channel picture");
            var checks = RecordingQc(page);
            var options = Part(workspace, "MonitorOptions");
            var preferences = workspace.GetType().GetProperty("SpeakerPreferences", Members)!;
            StudioWindowContract.CheckMonitorBindings(options, (FrameworkElement)page.FindName("SettingsPage"),
                () => ((CaptureRack.Core.Settings.DesktopPreferences)preferences.GetValue(workspace)!).AudioMonitorVolume,
                InvokeWindowKey);
            var mute = (Button)Part(options, "AudioMonitorMuteButton");
            var route = (ComboBox)Part(options, "AudioMonitorRoutePicker");
            bool PairActivityMatches(params bool[] expected) => route.Items.OfType<ComboBoxItem>().Take(4)
                .Select(item => item.Content is string name && name.EndsWith("●", StringComparison.Ordinal))
                .SequenceEqual(expected);
            await Until(() => PairActivityMatches(true, true, true, false), "measured activity on 1-6, silent pair 7-8");
            Button("PreviewButton");
            await Until(() => Field<TestSignalMonitorSession>("session") == null && PairActivityMatches(true, false, false, false),
                "stopped input clears measured pairs");
            Button("PreviewButton");
            await Until(() => record.IsEnabled && PairActivityMatches(true, true, true, false), "restarted input reacquires active pairs");
            var receiver = Field<TestSignalMonitorSession>("session")!;
            bool Muted() => Field<CaptureRack.Audio.SpeakerMonitor>("speaker")?.Enabled != true;
            var originalMute = Muted();
            var originalRoute = route.SelectedIndex;
            ChooseLayout(workspace, "Spectrum");
            var spectrumBody = Part(Part(workspace, "InstrumentDeck"), "SpectrumBody");
            await Until(() => Part(spectrumBody, "SpectrumPlot").ActualWidth > 2, "arranged PCM spectrum");
            var paint = workspace.GetType().GetMethod("PaintSpectrum", Members)!;
            var clear = workspace.GetType().GetMethod("ClearSpectrum", Members)!;
            StudioWindowContract.CheckIntermittentPcm(spectrumBody, levels => paint.Invoke(workspace, [levels]),
                () => clear.Invoke(workspace, null));
            var subtitle = (TextBlock)Part(Part(workspace, "InstrumentDeck"), "SecondaryInstrumentSubtitle");
            foreach (var (index, suffix) in new[] { (0, "Ch 1-2"), (3, "Ch 7-8"), (4, "MIX") })
            {
                route.SelectedIndex = index;
                if (index == 3)
                {
                    var oldPair = new CaptureRack.Audio.StereoLevels(0, 0, 0, 0, null, new float[] { -96, -6, -96 })
                        { ChannelCount = 8, SampleRate = 48000, SampleBits = 32, SpectrumFloorDbfs = -96 };
                    paint.Invoke(workspace, [oldPair]);
                    if (((Microsoft.UI.Xaml.Shapes.Polyline)Part(spectrumBody, "SpectrumTrace")).Points.Count != 0)
                        throw new InvalidDataException("A delayed window from pair 1-2 appeared on the 7-8 spectrum.");
                }
                await Until(() => subtitle.Text == "32-bit · 48 kHz · " + suffix, "spectrum route " + suffix);
            }
            var miniBar = Part(workspace, "FullCommands");
            var picture = Part(Part(workspace, "MonitorViewport"), "MonitorPicture");
            Press((Button)Part(picture, "PreviewFullscreenButton"));
            await Until(() => Part(workspace, "Toolbar").Visibility == Visibility.Collapsed, "live fullscreen transport");
            var shortcut = workspace.GetType().GetMethod("RunShortcut", Members)!;
            bool InvokeShortcut(string key) => (bool)shortcut.Invoke(workspace,
                [Enum.Parse(shortcut.GetParameters()[0].ParameterType, key)])!;
            var primary = Part(workspace, "CaptureCommands");
            capacityFolder.Text = "";
            await Until(() => !record.IsEnabled && !((Button)Part(miniBar, "RecordButton")).IsEnabled, "missing output");
            if (InvokeShortcut("Record")) throw new InvalidOperationException("Missing output allowed recording.");
            foreach (var panel in new[] { primary, miniBar })
                StudioWindowContract.CheckCommandHint(panel, "RecordButton", "Select an existing directory to save MOV recordings.");
            capacityFolder.Text = Evidence;
            await Until(() => record.IsEnabled && ((Button)Part(miniBar, "RecordButton")).IsEnabled, "restored output");
            foreach (var panel in new[] { primary, miniBar })
                StudioWindowContract.CheckCommandHint(panel, "RecordButton", null);
            var routeLabel = (TextBlock)Part(miniBar, "AudioRouteText");
            if (Part(miniBar, "PlaybackButtonHost").Visibility != Visibility.Collapsed || Part(miniBar, "ClockText").Visibility != Visibility.Collapsed)
                throw new InvalidDataException("Live preview exposed the RF file transport.");
            foreach (var (index, expected) in new (int, string?)[] { (3, "7-8"), (4, "MIX"), (0, null) })
            {
                route.SelectedIndex = index;
                await Until(() => expected == null ? routeLabel.Visibility == Visibility.Collapsed :
                    routeLabel.Visibility == Visibility.Visible && routeLabel.Text == expected, "fullscreen route " + index);
            }
            Press((Button)Part(miniBar, "ExitButton"));
            await Until(() => Part(workspace, "Toolbar").Visibility == Visibility.Visible && record.IsEnabled, "exit routed fullscreen preview");
            route.SelectedIndex = originalRoute;
            ChooseLayout(workspace, "Split");
            if (receiver != Field<TestSignalMonitorSession>("session")) throw new InvalidOperationException("Routing reopened the input.");
            var files = new List<string>();
            string priorMovie = "";
            bool caseSensitive = false;
            var checkFile = page.GetType().GetMethod("CheckFileAsync", Members)!;
            Task OpenQcFile(string path) => (Task)checkFile.Invoke(page, [path])!;
            var status = (InfoBar)page.FindName("Status");
            if (checks.Count != 0) throw new InvalidOperationException("Unexpected pending QC at startup.");
            var release = HoldQc(checks);
            try
            {
                // Hold the real QC queue deterministically until the second encoder is receiving samples.
                for (int index = 0; index < 2; index++)
                {
                    var videoCodec = FlyoutControl<ComboBox>("VideoCodec");
                    var audioCodec = FlyoutControl<ComboBox>("AudioCodec");
                    if (index == 1)
                    {
                        format.SelectedIndex = 1;
                        if (((ComboBoxItem)audioCodec.Items[3]).IsEnabled)
                            throw new InvalidOperationException("Stereo MP2 was enabled for an eight-channel recording.");
                        videoCodec.SelectedIndex = 5; // ProRes 422 LT
                        audioCodec.SelectedIndex = 2; // AAC-LC 320 kb/s
                    }
                    route.SelectedIndex = 0;
                    if (Muted()) Press(mute);
                    // The generated signal carries six distinct tones together in these intervals.
                    await Until(() => Frame() is var frame && frame >= 0 && (frame / 150) % 2 == 1 &&
                        frame % 150 < 100 && frame % 270 is >= 90 and < 230, "multi-tone signal");
                    void ToggleClip()
                    {
                        if (index == 0) Button("RecordButton");
                        else if (!InvokeShortcut("Record")) throw new InvalidOperationException("Recording shortcut rejected.");
                    }
                    Task CheckTransition(string caption, Func<Task> settle) => StudioWindowContract.CheckRecordingTransitionAsync(
                        (Border)Part(workspace, "FooterFinalizingPill"), (ProgressRing)Part(workspace, "FooterFinalizingSpinner"),
                        (TextBlock)Part(workspace, "FooterFinalizingText"), caption, ToggleClip, settle);
                    var previewName = ((TextBlock)Part(outputCard, "RecordingFilenamePreview")).Text;
                    await CheckTransition("Starting recording", () => Until(() => Recording()?.VideoFrames > 5, "first encoded packets"));
                    CheckDestination(outputCard, false);
                    if (InvokeShortcut("Preview")) throw new InvalidOperationException("Preview stopped during recording.");
                    StudioWindowContract.CheckCaptureActions(workspace, true);
                    if (index == 0)
                    {
                        picker.SetResult(lateFile);
                        await delayed;
                        if (File.Exists(Path.ChangeExtension(latePath, ".capture.json")) || checkButton.IsEnabled || recoverButton.IsEnabled)
                            throw new InvalidDataException("A picker completed during recording and started or enabled manual QC.");
                    }
                    if (format.IsEnabled || videoCodec.IsEnabled || audioCodec.IsEnabled ||
                        new[] { "BitratePresetAutoBtn", "BitratePreset15Btn", "BitratePreset25Btn", "BitratePreset50Btn",
                            "EnableDeinterlaceQuickButton" }.Any(name =>
                                ((Button)Control<UserControl>("OutputCard").FindName(name)).IsEnabled))
                        throw new InvalidOperationException("Recording settings still accept keyboard input during recording.");
                    var clip = Recording()!;
                    ClipFilenameCheck.Verify(previewName, clip.Path);
                    if (index == 0)
                    {
                        priorMovie = Path.ChangeExtension(clip.Path, ".mov");
                        File.Copy(Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_PRIOR_MOV")!, priorMovie);
                    }
                    if (index == 1)
                    {
                        var footer = Part(workspace, "Footer");
                        if (((TextBlock)Part(footer, "FooterQcStageText")).Text != "Background QC (1)" ||
                            ((Button)Part(footer, "CancelQcButton")).Visibility != Visibility.Collapsed)
                            throw new InvalidDataException("The queued file must remain in background QC during the second clip.");
                        if (File.Exists(Path.ChangeExtension(files[0], ".capture.json")))
                            throw new InvalidOperationException("QC gate did not hold the first clip.");
                        await StudioWindowContract.CheckRecordingNavigationAsync(page, Header(page), outputCard,
                            Labels(outputCard), Press, Until);
                        if (!ReferenceEquals(clip, Recording()) ||
                            Part(qcPanel, "QcHistoryList") is not Control { IsEnabled: true })
                            throw new InvalidDataException("Navigation changed the recording or disabled history.");
                        release.TrySetResult();
                    }
                    ChooseLayout(workspace, index == 0 ? "Scopes" : "Spectrum");
                    route.SelectedIndex = 3;
                    Press(mute);
                    if (route.SelectedIndex != 3 || !Muted())
                        throw new InvalidOperationException("The speaker controls did not apply the selected route and mute.");
                    await Until(() => clip.Completion.IsCompleted || clip.VideoFrames >= 190, "recording on muted 7/8 monitor route");
                    if (clip.Completion.IsCompleted)
                    {
                        await clip.Completion;
                        throw new InvalidOperationException("The recording ended before the stop command.");
                    }
                    Task StopClip() => CheckTransition("Stop recording", () =>
                        Until(() => record.IsEnabled && Recording() is null, "finalization"));
                    if (index == 0)
                        await StudioWindowContract.StopFromSettingsAsync(page, Press, Until, StopClip);
                    else
                        await StopClip();
                    CheckDestination(outputCard, true);
                    files.Add((await clip.Completion).Path);
                    if (index == 0)
                    {
                        Navigate(page, "QcModeButton");
                        var pendingFile = page.GetType().GetMethod("ShowPendingRecordingAsync", Members)!;
                        Task<bool> Reserved(string path) => (Task<bool>)pendingFile.Invoke(page, [path])!;
                        if (!await Reserved(files[0])) throw new InvalidDataException("Published clip lost its QC reservation.");
                        if (status.Title != "Recorded clip" ||
                            File.Exists(Path.ChangeExtension(files[0], ".capture.json")))
                            throw new InvalidOperationException("Opening the queued published clip started a second QC check.");
                        var alias = Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_DIRECTORY_ALIAS")!;
                        if (!await Reserved(Path.Combine(alias, Path.GetFileName(files[0]))) ||
                            status.Title != "Recorded clip" || File.Exists(Path.ChangeExtension(files[0], ".capture.json")))
                            throw new InvalidOperationException("The aliased output directory bypassed the recording QC queue.");
                        if (!await Reserved(Path.Combine(alias, Path.GetFileName(priorMovie))) || status.Title != "QC report names in use")
                            throw new InvalidOperationException("The aliased older MOV could overwrite the recording report.");
                        if (!await Reserved(priorMovie) || status.Title != "QC report names in use" || File.Exists(Path.ChangeExtension(priorMovie, ".capture.json")))
                            throw new InvalidOperationException("The older MOV was confused with the queued recording.");
                        var alternate = Path.Combine(Evidence, Path.GetFileNameWithoutExtension(files[0]).ToUpperInvariant() + Path.GetExtension(files[0]));
                        caseSensitive = !File.Exists(alternate);
                        if (caseSensitive) File.Copy(files[0], alternate);
                        if (await Reserved(alternate) == caseSensitive || (!caseSensitive && status.Title != "Recorded clip"))
                            throw new InvalidOperationException("The QC check did not respect the volume's filename casing.");
                        Navigate(page, "CaptureModeButton");
                    }
                    if (Field<TestSignalMonitorSession>("session") != receiver)
                        throw new InvalidOperationException("The recording or layout transition reopened the receiver.");
                    ChooseLayout(workspace, "Split");
                    int stoppedAt = Frame();
                    var meter = (TextBlock)Control<UserControl>("AudioPanel").FindName("LeftLevel");
                    await Until(() => Frame() > stoppedAt && meter.Text == "−∞", "silent 7/8 meter after stop");
                    StudioWindowContract.CheckCaptureActions(workspace, false);
                    route.SelectedIndex = 0;
                    await Until(() => HasPeak(meter), "PCM level returning on 1/2 after stop");
                }
                await Until(() => files.All(path => File.Exists(Path.ChangeExtension(path, ".capture.json"))), "both QC reports");
                Button("PreviewButton");
                await Until(() => Field<TestSignalMonitorSession>("session") == null && checkButton.IsEnabled && recoverButton.IsEnabled,
                    "manual QC available after stopping the test signal");
                Navigate(page, "QcModeButton");
                if (caseSensitive)
                {
                    var alternate = Path.Combine(Evidence, Path.GetFileNameWithoutExtension(files[0]).ToUpperInvariant() + Path.GetExtension(files[0]));
                    await OpenQcFile(alternate);
                    if (!File.Exists(Path.ChangeExtension(alternate, ".capture.json"))) throw new InvalidDataException("Missing independent QC report.");
                }
                await OpenQcFile(priorMovie);
                var priorReport = Path.ChangeExtension(priorMovie, null) + "-qc2.capture.json";
                using (var priorQc = JsonDocument.Parse(File.ReadAllText(priorReport)))
                    if (priorQc.RootElement.GetProperty("file").GetString() != priorMovie ||
                        priorQc.RootElement.GetProperty("qc").GetProperty("decoded").GetProperty("videoFrames").GetInt32() != 5)
                        throw new InvalidOperationException("Retrying the older MOV did not check its own five frames.");
                Navigate(page, "CaptureModeButton");
                Button("PreviewButton");
                await Until(() => record.IsEnabled, "preview resumed after manual QC");
                Control<TextBox>("OutputDirectory").Text = Directory.CreateDirectory(Path.Combine(Evidence, "report-conflict")).FullName;
                Button("RecordButton");
                await Until(() => Recording()?.VideoFrames >= 3, "report conflict clip");
                var conflicting = Recording()!;
                Action<NativeContainerAttempt> reserveReport = attempt =>
                {
                    if (attempt.Status == NativeContainerStatus.Selected)
                        File.WriteAllText(Path.ChangeExtension(conflicting.Path, attempt.Container.ToLowerInvariant()) + ".encoding.json", "prior report");
                };
                conflicting.GetType().GetEvent("ContainerAttempted", Members)!.GetAddMethod(true)!.Invoke(conflicting, [reserveReport]);
                Button("RecordButton");
                await Until(() => conflicting.Completion.IsFaulted && record.IsEnabled, "late report conflict");
                var savedWithReportError = conflicting.PublishedPath ?? throw new InvalidOperationException("Lost published clip path.");
                var displayedFile = (TextBlock)Part(storageFooter, "StatusFileName");
                if (displayedFile.Visibility != Visibility.Visible || displayedFile.Text != Path.GetFileName(savedWithReportError) ||
                    !Equals(ToolTipService.GetToolTip(displayedFile), savedWithReportError))
                    throw new InvalidDataException("The failed clip footer lost the actual media path.");
                Navigate(page, "QcModeButton");
                await Until(() => ClipEntries(page).Any(row =>
                    Equals(row.GetType().GetProperty("FilePath")!.GetValue(row), savedWithReportError) &&
                    row.GetType().GetProperty("Summary")!.GetValue(row) is string historyStatus && historyStatus.Contains(".checkpoint.json")),
                    "published clip and checkpoint in failed history entry");
                if (!File.Exists(savedWithReportError) || File.ReadAllText(savedWithReportError + ".encoding.json") != "prior report")
                    throw new InvalidOperationException("The collision changed the published media or earlier encoding report.");
                Navigate(page, "CaptureModeButton");
                Control<TextBox>("OutputDirectory").Text = Directory.CreateDirectory(Path.Combine(Evidence, "closing-clip")).FullName;
                Button("RecordButton");
                await Until(() => Recording()?.VideoFrames >= 5, "active clip before window close");
                File.WriteAllText(Path.Combine(Evidence, "window.json"), JsonSerializer.Serialize(new { files, frameAfterStop = Frame(), savedWithReportError, priorMovie, caseSensitive }));
            }
            finally
            {
                release.TrySetResult();
                route.SelectedIndex = originalRoute;
                if (Muted() != originalMute) Press(mute);
            }
        }
        catch (Exception ex) { SaveError(ex); }
        finally { window.Close(); }
    }
}
