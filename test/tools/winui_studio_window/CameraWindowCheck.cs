using System.Text.Json;
using CaptureRack.DirectShow.Windows.Capture;
using CaptureRack.Audio;
using CaptureRack.Recording;
using CaptureRack.DeckLink;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace CaptureRack.App.Views;

public sealed partial class DirectShowCapabilitiesView
{
#if STUDIO_CAMERA_REPORT
    private static DirectShowGraphRunner? evidenceGraph;
    private static DirectShowCaptureResult RunEvidenceGraph(DirectShowCaptureRequest request,
        Action<DirectShowFormat, DirectShowFormat?> formats, CaptureRack.Core.CaptureSampleHandler video,
        CaptureRack.Core.CaptureSampleHandler audio, CancellationToken stop,
        Action<Func<DirectShowControlChange?, DirectShowControl[]>> controls, Action<string> trace) =>
        (evidenceGraph ?? throw new InvalidOperationException("Unexpected camera graph"))(request, formats, video, audio, stop, controls, trace);

    private async Task CheckLiveEvidencePanel(DirectShowDevice device, DirectShowFormat video)
    {
        var pcm = new DirectShowFormat(8, "audio", "Audio", "audio", Guid.Empty, Guid.Empty, Guid.Empty)
        { SampleRate = 48000, BitsPerSample = 16, Channels = 2, BlockAlign = 4, WaveFormatTag = 1 };
        DirectShowStreamStats stats = new(2, 8, 0, 0, 0, null, null, null, 4, 4);
        var old = new DirectShowCaptureResult(device, video, pcm, stats with { Samples = 37 }, stats with { Samples = 49 }, 3, "sampled", null);
        int frameBytes = checked(video.Width!.Value * video.Height!.Value * 2);
        var check = JsonSerializer.SerializeToElement(new
        {
            Result = old,
            FirstVideoPacket = new { Bytes = frameBytes, Start = TimeSpan.FromMilliseconds(1), End = TimeSpan.FromMilliseconds(41) },
            FirstAudioPacket = new { Bytes = 16, Start = TimeSpan.FromMilliseconds(6), End = TimeSpan.FromMilliseconds(7) }
        }).Deserialize<DirectShowDiagnosticCheck>()!;
        formatChecks.SetResult(true, check);
        negotiated = sampled = old;
        RenderEvidence();
        var rows = new Dictionary<string, object>();
        var metrics = new Dictionary<string, object>();
        void Measure(string key) => metrics[key] = BuildLiveTelemetry(3, label => label, System.Globalization.CultureInfo.InvariantCulture);
        Measure("idle");
        var names = new Dictionary<string, string?>();
        void InspectNames(string phase)
        {
#if STUDIO_CAMERA_STATE
            var original = recording.Target;
#else
            var original = previewEncoding;
#endif
            try
            {
                foreach (var output in Enum.GetValues<RecordingOutput>())
                {
                    foreach (var audio in Enum.GetValues<RecordingAudioCodec>())
                    {
#if STUDIO_CAMERA_STATE
                        recording.Target = new(() => "", () => "", () => new(), () => new(output, AudioCodec: audio));
#else
                        previewEncoding = () => new RecordingEncoding(output, AudioCodec: audio);
#endif
                        names[$"{phase}/{output}/{audio}"] = BuildFilenamePreview(" Tape/01 ");
                    }
                }
            }
#if STUDIO_CAMERA_STATE
            finally { recording.Target = original; }
#else
            finally { previewEncoding = original; }
#endif
        }
        InspectNames("idle");
        void Row(string key, string negotiatedText, string sampleText) => rows[key] = new
        {
            actual = new[] { Details.NegotiatedText.Text, Details.SampleText.Text }, expected = new[] { negotiatedText, sampleText }
        };
        string VideoCount(long n) => string.Format(L("DsSamples"), L("DsVideo"), n);
        string manualText = typeof(DirectShowDiagnosticCheck).GetProperty("FirstVideoPacket") == null
            ? string.Join("\n", VideoCount(37), string.Format(L("DsSamples"), L("DsAudio"), 49), string.Format(L("DsDriverDrops"), 3))
            : string.Join("\n", "Video · 37 packets", "Audio · 49 packets", "Driver-reported drops · 3",
                $"First Video packet · {frameBytes:N0} B · {L(ScanOrder(video))} · 1–41 ms",
                "First Audio packet · 16 B · 4 PCM frames · 6–7 ms");
        Row("manual", DescribeSelection(video, pcm), manualText);
        comparisonReport = null;
        CopyDiagnosticsClicked(Details.CopyDiagnosticsButton, new RoutedEventArgs());
        for (int i = 0; i < 500 && comparisonReport == null; ++i) await Task.Delay(10);
        using (var doc = JsonDocument.Parse(comparisonReport ?? throw new TimeoutException("Copy manual packet report")))
            File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_CHECK")!, "camera-manual.json"),
                doc.RootElement.GetProperty("Sample").GetRawText());
        using var advance = new SemaphoreSlim(0);
        using var delivered = new SemaphoreSlim(0);
        using var feed = new PreviewFeed();
        evidenceGraph = (_, formats, onVideo, onAudio, stop, _, _) =>
        {
            void Next()
            {
                delivered.Release();
                if (!advance.Wait(TimeSpan.FromSeconds(15), stop)) throw new TimeoutException("camera panel fixture");
            }
            Next();
            formats(video, pcm);
            Next();
            onVideo(new(new byte[frameBytes], false));
            Next();
            onAudio(new(new byte[16], false));
            Next();
            onVideo(new(new byte[frameBytes], false));
            onAudio(new(new byte[32], false));
            Next();
            return new(device, video, pcm, stats, stats, null, "complete", null);
        };
        try
        {
            var running = RunPreviewAsync(feed, device, video, pcm);
            async Task Observe(string key, string format, string samples)
            {
                if (!await delivered.WaitAsync(TimeSpan.FromSeconds(15))) throw new TimeoutException(key);
                var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => drained.SetResult());
                await drained.Task;
                Row(key, format, samples);
                int expected = key switch { "firstVideo" or "firstAudio" => 1, "later" => 2, _ => 0 };
                for (int i = 0; i < 500 && DecodedFrames < expected; i++) await Task.Delay(10);
                Measure(key);
                InspectNames(key);
                advance.Release();
            }
            var waitingSample = L("CameraWaitingSample");
            var negotiatedText = DescribeSelection(video, pcm);
            var first = $"{frameBytes:N0} B · {L(ScanOrder(video))}";
            var both = first + "\n" + L("DsAudio") + " · 16 B";
            await Observe("opening", L("CameraWaitingFormat"), waitingSample);
            await Observe("negotiated", negotiatedText, waitingSample);
            await Observe("firstVideo", negotiatedText, first);
            await Observe("firstAudio", negotiatedText, both);
            await Observe("later", negotiatedText, both);
            await running;
            Measure("stopped");
            InspectNames("stopped");
            File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_CHECK")!, "camera-names.json"),
                JsonSerializer.Serialize(names));
            File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_CHECK")!, "camera-metrics.json"),
                JsonSerializer.Serialize(metrics));
            Row("stopped", negotiatedText, VideoCount(2) + "\n" + string.Format(L("DsSamples"), L("DsAudio"), 2));
            RenderEvidence();
            Row("redrawn", negotiatedText, both);
            evidenceGraph = (_, formats, onVideo, _, _, _, _) =>
            {
                formats(video, null);
                onVideo(new(new byte[1], false));
                onVideo(new(new byte[frameBytes], false));
                return new(device, video, null, stats, null, null, "complete", null);
            };
            await RunPreviewAsync(feed, device, video, null);
            Row("shortThenValid", Describe(video), $"1 B · {L(ScanOrder(video))} · {L("CameraInvalidVideoSample")}");
            evidenceGraph = (_, formats, _, _, _, _, _) =>
            {
                formats(video, null);
                return new(device, video, null, stats with { Samples = 0 }, null, null, "complete", null);
            };
            await RunPreviewAsync(feed, device, video, null);
            Row("empty", Describe(video), L("CameraNoSample"));
            var lastReport = previewDiagnostic;
            await VerifyAsync(false); // The fixture camera is absent from the real worker's device catalog.
            Row("manualAgain", L("DsNotTested"), manualText);
            if (lastReport is null || lastReport != previewDiagnostic)
                throw new InvalidDataException("Manual inspection replaced the finished preview report.");
            var picker = SourceCard.ResolutionPicker;
            int original = picker.SelectedIndex;
            picker.SelectedIndex = original == 0 ? 1 : 0;
            if (picker.SelectedIndex < 0 || previewDiagnostic != null)
                throw new InvalidDataException("Changing resolution retained the previous preview.");
            picker.SelectedIndex = original;
            Row("reset", L("DsNotTested"), L("DsNotTested"));
            File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_CHECK")!, "camera-live-panel.json"),
                JsonSerializer.Serialize(rows));
        }
        finally { evidenceGraph = null; }
    }

    private async Task CheckStopDuringReport(DirectShowDevice device, DirectShowFormat video, bool closing)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        evidenceGraph = (_, _, _, _, stop, _, _) =>
        {
            ready.SetResult();
            if (!stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(15))) throw new TimeoutException("Stop camera graph");
            throw new OperationCanceledException(stop);
        };
        using var feed = new PreviewFeed();
        var running = RunPreviewAsync(feed, device, video, null);
        bool requested = false;
        Task close = Task.CompletedTask;
        void StopOnInspection(object? sender, EventArgs args)
        {
            if (requested || SourceCard.BusyBar.Visibility != Visibility.Visible) return;
            requested = true;
            if (closing) close = StopForCloseAsync();
            else StopPreview();
        }
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
            comparisonReport = null;
            StateChanged += StopOnInspection;
            CopyDiagnosticsClicked(Details.CopyDiagnosticsButton, new RoutedEventArgs());
            if (!requested) throw new InvalidDataException("The native preview report never started.");
            await Task.WhenAll(running, close).WaitAsync(TimeSpan.FromSeconds(15));
            for (int i = 0; i < 500 && SourceCard.BusyBar.Visibility == Visibility.Visible; i++) await Task.Delay(10);
            if (IsCapturing || SourceCard.BusyBar.Visibility == Visibility.Visible || comparisonReport != null)
                throw new InvalidDataException("Stopped DirectShow inspection retained the graph or published a stale report.");
        }
        finally
        {
            StateChanged -= StopOnInspection;
            StopPreview();
            evidenceGraph = null;
        }
    }

    private string? comparisonReport;
    private void CaptureReportForComparison(string report) => comparisonReport = report;

    private async Task CheckDeliveredPcmReport(DirectShowDevice device, DirectShowFormat video)
    {
        // Capture-only packets keep the compare independent of asynchronous preview decode scheduling.
        video = video with { FourCc = "MPG2" };
        var pcm = new DirectShowFormat(7, "audio", "Audio", "audio", Guid.Empty, Guid.Empty, Guid.Empty)
        { SampleRate = 48000, BitsPerSample = 24, Channels = 2, BlockAlign = 8, WaveFormatTag = 1 };
        var snapshots = new Dictionary<string, JsonElement>();
        using var feed = new PreviewFeed();
        DirectShowPreviewSession? session = null;
        void Snapshot(string key, string state = "active") =>
            snapshots.Add(key, JsonSerializer.SerializeToElement(SnapshotPreview(session!, state), DiagnosticJsonOptions));
        session = new(feed, (_, formats, onVideo, audio, _, _, _) =>
        {
            formats(video, null);
            Snapshot("videoOnly");
            formats(video, pcm);
            Snapshot("negotiated");
            audio(new(new byte[16], true, TimeSpan.FromMilliseconds(6), TimeSpan.FromMilliseconds(7)));
            Snapshot("first");
            onVideo(new(new byte[1], true, TimeSpan.FromMilliseconds(11), TimeSpan.FromMilliseconds(51)));
            Snapshot("firstVideo");
            onVideo(new(new byte[12], false));
            audio(new(new byte[32], false));
            Snapshot("later");
            DirectShowStreamStats empty = new(0, 0, 0, 0, 0, null, null, null, null, null);
            return new(device, video, pcm, empty, empty, null, "cancelled", null);
        }, (_, _, _) => throw new InvalidOperationException("Unexpected JPEG"));
        await session.RunAsync(new(device.Id, video.Index, pcm.Index, TimeSpan.Zero), CancellationToken.None);
        previewDiagnostic = SnapshotPreview(session, "cancelled");
        comparisonReport = null;
        CopyDiagnosticsClicked(Details.CopyDiagnosticsButton, new RoutedEventArgs());
        for (int i = 0; i < 500 && comparisonReport == null; i++) await Task.Delay(10);
        using var copy = JsonDocument.Parse(comparisonReport ?? throw new TimeoutException("Copy stopped PCM report"));
        snapshots.Add("stopped", copy.RootElement.GetProperty("Preview").Clone());
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_CHECK")!, "camera-pcm.json"),
            JsonSerializer.Serialize(snapshots));
    }
#endif

    internal ComboBox CheckDevicePicker => DevicePicker;

    internal JsonElement CheckRunningPreviewDiagnostic() =>
        JsonSerializer.SerializeToElement(SnapshotPreview(liveSession.Preview!, "active"), DiagnosticJsonOptions);

    internal async Task<object> CheckFormats(Func<string, string> localize, Action mount)
    {
        populated = true;
        Bind(localize);
        mount();
        var device = new DirectShowDevice(0, "fixture-camera", "Fixture camera");
        static DirectShowFormat Video(int index, int width, string encoding, long interval, uint? scan = null) =>
            new(index, "capture", "Capture", "video", Guid.Empty, Guid.Empty, Guid.Empty)
            {
                FourCc = encoding, Width = width, Height = width == 720 ? 480 : 720,
                FrameInterval100ns = interval, InterlaceFlags = scan
            };
        DirectShowFormat[] modes =
        [
            Video(1, 720, "YUY2", 333667), Video(2, 720, "YUY2", 333667, 5),
            Video(3, 720, "NV12", 333667), Video(4, 1280, "NV12", 333667),
            Video(5, 1280, "NV12", 166833), Video(6, 1280, "MJPG", 166833)
        ];
        updatingPickers = true;
        DevicePicker.ItemsSource = new[] { device };
        DevicePicker.SelectedIndex = 0;
        updatingPickers = false;
#if STUDIO_CAMERA_REPORT
        var formatAvailability = new List<object>();
        foreach (var tag in new[] { "YUY2", "MPG2", "ZZZZ" })
        {
            capabilities = new(device, false, new[] { Video(1, 720, tag, 333667) });
            PopulateFormats(null, null);
            RenderEvidence();
            UpdateLayout();
            var banner = StudioWindowContract.FindVisible(this, "PreviewUnavailable") as TextBlock;
            formatAvailability.Add(new { encoding = tag, preview = HasPreview, record = SupportsRecording,
                start = CanStart, sample = Details.SampleButton.IsEnabled, negotiate = Details.NegotiateButton.IsEnabled,
                hint = banner?.Text });
        }
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_CHECK")!, "camera-availability.json"),
            JsonSerializer.Serialize(formatAvailability));
#endif
        capabilities = new(device, false, modes);
        PopulateFormats(null, null);
        RenderEvidence();
        UpdateLayout();
        ComboBox Picker(string name) => (ComboBox)(StudioWindowContract.FindVisible(this, name) ?? throw new InvalidOperationException(name));
        var resolutionPicker = Picker("ResolutionPicker");
        var frameRatePicker = Picker("FrameRatePicker");
        var colorSpacePicker = Picker("ColorSpacePicker");
        var result = new List<object>();
#if STUDIO_CAMERA_STATE
        var initialTarget = recording.Target;
#else
        var initialFolder = outputDirectory;
        var initialReport = savedReportPath;
#endif
        foreach (var folder in new[] { "", "relative", Path.GetTempPath() })
        foreach (var clipReport in new string?[] { null, "test.capture.json" })
        {
#if STUDIO_CAMERA_STATE
            recording.Target = new(() => folder, () => "", () => new(), () => new());
            recording.Present(new("test.mkv", clipReport, null, null, null), L, null);
#else
            outputDirectory = () => folder;
            savedReportPath = clipReport;
#endif
            NotifyOutputFolderChanged();
            UpdateLayout();
            var hint = StudioWindowContract.FindVisible(this, "RecordingHint") as TextBlock;
            var button = StudioWindowContract.FindVisible(this, "OpenRecordingReportButton") as Button;
            if ((clipReport != null) != (button != null))
                throw new InvalidDataException("The recording report button disagrees with the published report.");
            result.Add(new { hasFolder = Directory.Exists(folder), clipReport, hint = hint?.Text, button = button?.Content?.ToString() });
        }
#if STUDIO_CAMERA_STATE
        recording.Target = initialTarget;
        recording.Reset();
#else
        outputDirectory = initialFolder;
        savedReportPath = initialReport;
#endif
        NotifyOutputFolderChanged();
        var oldTheme = RequestedTheme;
        foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        {
            RequestedTheme = theme;
            foreach (var severity in Enum.GetValues<InfoBarSeverity>())
            {
                var message = severity == InfoBarSeverity.Error ? "driver read failed" : "  ";
                ShowNotice("DsFailed", severity, message);
                UpdateLayout();
                var border = (Border)StudioWindowContract.FindVisible(this, "NoticeBanner")!;
                var icon = (FontIcon)StudioWindowContract.FindVisible(this, "NoticeIcon")!;
                var title = (TextBlock)StudioWindowContract.FindVisible(this, "NoticeTitle")!;
                var detail = StudioWindowContract.FindVisible(this, "NoticeMessage") as TextBlock;
                if (title.Text != localize("DsFailed") || detail?.Text != (severity == InfoBarSeverity.Error ? message : null))
                    throw new InvalidDataException($"Camera notice lost its title or driver detail for {severity}.");
                string Color(Microsoft.UI.Xaml.Media.Brush brush) => ((Microsoft.UI.Xaml.Media.SolidColorBrush)brush).Color.ToString();
                result.Add(new { theme, severity, title.Text, detail = detail?.Text, icon.Glyph,
                    background = Color(border.Background), edge = Color(border.BorderBrush), foreground = Color(icon.Foreground),
                    border.ActualWidth, border.ActualHeight });
            }
        }
        HideNotice();
        RequestedTheme = oldTheme;
        UpdateLayout();
        if (StudioWindowContract.FindVisible(this, "NoticeBanner") != null)
            throw new InvalidDataException("A cleared camera notice is still visible.");
        void Snapshot(int expected)
        {
            UpdateLayout();
            if (VideoFormat?.Index != expected || FormatPanel.Visibility != Visibility.Visible ||
                AudioGroup.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Unexpected camera mode " + expected);
            object State(ComboBox picker)
            {
                var origin = picker.TransformToVisual(this).TransformPoint(new Point());
                return new { picker.SelectedIndex, labels = picker.Items.Select(i => i.GetType().GetProperty("Label")!.GetValue(i)).ToArray(),
                    origin.X, origin.Y, picker.ActualWidth, picker.ActualHeight, picker.IsEnabled };
            }
            result.Add(new { expected, resolution = State(resolutionPicker), rate = State(frameRatePicker), encoding = State(colorSpacePicker) });
        }
        Snapshot(2);
        colorSpacePicker.SelectedIndex = 1;
        Snapshot(3);
        resolutionPicker.SelectedIndex = 1;
        Snapshot(4);
        frameRatePicker.SelectedIndex = 1;
        Snapshot(5);
        colorSpacePicker.SelectedIndex = 1;
        Snapshot(6);
        var remembered = ExportSettings();
        RestoreSettings(remembered);
        capabilities = new(device, false, modes.Reverse().ToArray());
        PopulateFormats(null, null);
        Snapshot(6);
        var restored = ExportSettings();
        if (remembered != restored || restored.DeviceId != device.Id || restored.VideoFormatIndex != 6)
            throw new InvalidDataException("Reordering advertised modes changed the saved DirectShow selection.");
        result.Add(new { restoredProfile = restored });
        capabilities = new(device, false, modes);
        PopulateFormats(null, null);
        resolutionPicker.SelectedIndex = 0;
        Snapshot(2);
        if (SourceCard.VideoSourcePanel.Visibility != Visibility.Collapsed)
            throw new InvalidDataException("A device without crossbar routes showed an input picker.");
        DirectShowInputRoute composite = new(1, new(0, "Composite"));
        DirectShowInputRoute svideo = new(1, new(2, "S-Video"));
        var noCrossbar = capabilities;
        capabilities = noCrossbar with { Inputs = [composite, svideo], CurrentInput = svideo };
        PopulateFormats();
        RenderEvidence();
        if (SourceCard.VideoSourcePanel.Visibility != Visibility.Visible || !SourceCard.VideoSourcePicker.IsEnabled ||
            !Equals(SourceCard.VideoSourcePicker.SelectedItem, svideo.Input) || VideoFormat?.Index != 2)
            throw new InvalidDataException("The shared input picker did not reflect the driver's routed input.");
        (TaskCompletionSource Release, Task Running) HoldQuery()
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return (release, RunAsync(_ => release.Task));
        }
        var busy = HoldQuery();
        if (SourceCard.VideoSourcePicker.IsEnabled) throw new InvalidDataException("Input routing enabled during device inspection.");
        busy.Release.SetResult();
        await busy.Running;
        capabilities = noCrossbar;
        PopulateFormats();
        RenderEvidence();
        DirectShowControl[] properties =
        [
            new("Focus", 0, 255, 5, 25, 50, DirectShowControlMode.Auto | DirectShowControlMode.Manual, DirectShowControlMode.Auto),
            new("FieldOfView", 65, 90, 1, 78, 90, DirectShowControlMode.Manual, DirectShowControlMode.Manual) { Choices = [65, 78, 90] },
            new("ColorEnable", 0, 1, 1, 0, 1, DirectShowControlMode.Manual, DirectShowControlMode.Manual),
            new("Brightness", -4, 4, 1, null, -2, DirectShowControlMode.Manual, DirectShowControlMode.Manual),
        ];
        busy = HoldQuery();
        SetCameraControls(properties, null);
        UpdateCameraControlState();
        UpdateLayout();
        var toggle = (Button)StudioWindowContract.FindVisible(this, "CameraControlsToggleButton")!;
        var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(toggle);
        ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(
            Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
        for (int attempts = 0; attempts < 100 && StudioWindowContract.FindVisible(this, "CameraControlPicker") == null; attempts++)
        {
            await Task.Delay(20);
            UpdateLayout();
        }
        busy.Release.SetResult();
        await busy.Running;
        UpdateCameraControlState();
        var property = Picker("CameraControlPicker");
        FrameworkElement? Visible(string name) => StudioWindowContract.FindVisible(this, name);
        void CameraSnapshot()
        {
            UpdateLayout();
            var slider = Visible("CameraControlValue") as Slider;
            var choices = Visible("CameraControlChoices") as ComboBox;
            var automatic = Visible("CameraControlAuto") as CheckBox;
            result.Add(new { property = property.SelectedIndex, editable = property.IsEnabled,
                auto = automatic?.IsChecked, value = slider?.Value, step = slider?.StepFrequency, valueEnabled = slider?.IsEnabled,
                choices = choices?.Items.Select(item => item.GetType().GetProperty("Label")!.GetValue(item)).ToArray(),
                choice = choices?.SelectedIndex, pending = Visible("CameraPendingBadge") != null,
                reset = (Visible("ResetCameraControlButton") as Button)?.IsEnabled, apply = (Visible("ApplyCameraControlButton") as Button)?.IsEnabled });
        }
        CameraSnapshot();
        ((CheckBox)Visible("CameraControlAuto")!).IsChecked = false;
        ((Slider)Visible("CameraControlValue")!).Value = 75;
        CameraSnapshot();
        property.SelectedIndex = 1;
        UpdateLayout();
        Picker("CameraControlChoices").SelectedIndex = 1;
        CameraSnapshot();
        property.SelectedIndex = 2;
        CameraSnapshot();
        property.SelectedIndex = 3;
        CameraSnapshot();
        busy = HoldQuery();
        UpdateCameraControlState();
        CameraSnapshot();
        busy.Release.SetResult();
        await busy.Running;
        UpdateCameraControlState();

        var detailsToggle = (Button)Visible("DetailsToggleButton")!;
        var detailsPeer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(detailsToggle);
        ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)detailsPeer.GetPattern(
            Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
        for (int attempts = 0; attempts < 100 && Visible("AdvertisedText") == null; attempts++)
            await Task.Delay(10);
        void DetailsSnapshot()
        {
            UpdateLayout();
            string Text(string name) => ((TextBlock)Visible(name)!).Text;
            result.Add(new { refresh = SourceCard.RefreshButton.IsEnabled, device = DevicePicker.IsEnabled,
                route = SourceCard.VideoSourcePicker.IsEnabled, format = SourceCard.ResolutionPicker.IsEnabled,
                busy = SourceCard.BusyBar.Visibility.ToString(), advertised = Text("AdvertisedText"), negotiated = Text("NegotiatedText"),
                samples = Text("SampleText"), negotiateEnabled = ((Button)Visible("NegotiateButton")!).IsEnabled,
                sampleEnabled = ((Button)Visible("SampleButton")!).IsEnabled, copyEnabled = ((Button)Visible("CopyDiagnosticsButton")!).IsEnabled });
        }
        DetailsSnapshot();
        var actual = Video(7, 1280, "YUY2", 400000);
        DirectShowStreamStats stats = new(3, 7680, 3, 0, 0, 0, 800000, 1200000, 2560, 2560);
        negotiated = new(device, actual, null, stats, null, null, "negotiated", null);
        RenderEvidence();
        DetailsSnapshot();
        sampled = negotiated with { DriverDroppedFrames = 2, StopReason = "sample" };
        busy = HoldQuery();
        RenderEvidence();
        DetailsSnapshot();
        busy.Release.SetResult();
        await busy.Running;
#if STUDIO_CAMERA_REPORT
        previewDiagnostic = new("cancelled", actual, null, 3, 3, 0, null);
        capabilities = noCrossbar with { CurrentInput = svideo };
        RenderEvidence();
        CopyDiagnosticsClicked(Details.CopyDiagnosticsButton, new RoutedEventArgs());
        for (int attempt = 0; attempt < 500 && comparisonReport == null; attempt++)
            await Task.Delay(10);
        var report = System.Text.Json.Nodes.JsonNode.Parse(comparisonReport ?? throw new TimeoutException("DirectShow report"))!.AsObject();
        if (report["CapturedAt"]?.GetValue<DateTimeOffset>() == null ||
            report["FormatDiscovery"]?["AdvertisedFormatCount"]?.GetValue<int>() != modes.Length ||
            report["Preview"]?["ReceivedFrames"]?.GetValue<long>() != 3 ||
            report["InputRoute"] == null || report["SelectedFormats"]?["Video"] == null)
            throw new InvalidDataException("The copied DirectShow report lost the selected camera or measured stream.");
        report.Remove("CapturedAt");
        result.Add(new { copiedReport = report });
        await CheckLiveEvidencePanel(device, modes[0]);
        await CheckDeliveredPcmReport(device, modes[0]);
        await CheckStopDuringReport(device, modes[0], closing: false);
        await CheckStopDuringReport(device, modes[0], closing: true);
#endif
        ClearTests();
        RenderEvidence();
        DetailsSnapshot();
        return result;
    }
}

public sealed partial class DeckLinkInspectorView
{
    internal object CheckRouting(Func<string, string> localize)
    {
        VideoMode sd = new(1, "SD", 720, 576, 1, 25, 0);
        VideoMode hd = new(2, "HD", 1920, 1080, 1001, 30000, 0);
        VideoInputSource[] videoInputs =
        [
            new(1, "SDI", new[] { sd, hd }, new[] { sd }),
            new(2, "HDMI", new[] { hd }, new[] { hd })
        ];
        AudioInputSource[] audioInputs = [new(1, "Embedded"), new(16, "Analog RCA")];
        var device = new CaptureDevice(0, "Fixture", "SDI", "Embedded", new[] { sd }, true, true,
            videoInputs, audioInputs, false) { PersistentId = 42, MaxAudioChannels = 16 };
        var result = new List<object>();
        void Snapshot()
        {
            UpdateLayout();
            object Bounds(Control element)
            {
                var position = element.TransformToVisual(this).TransformPoint(new Point());
                return new { position.X, position.Y, element.ActualWidth, element.ActualHeight, element.IsEnabled };
            }
            result.Add(new { device = SelectedDevice?.PersistentId, video = SelectedVideoSource?.Id,
                audio = SelectedAudioSource?.Id, mode = SelectedMode?.Id, SelectedVideoFormat, SelectedAudioChannels,
                depths = new[] { VideoFormat8Button.IsEnabled, VideoFormat10Button.IsEnabled, AudioFormat16Button.IsEnabled, AudioFormat32Button.IsEnabled },
                modes = ModePicker.Items.Cast<DeckLinkModeOption>().Select(m => m.Label).ToArray(),
                channels = new[] { AudioChannels2Button.IsEnabled, AudioChannels8Button.IsEnabled, AudioChannels16Button.IsEnabled },
                bounds = new[] { Bounds(DevicePicker), Bounds(VideoInputPicker), Bounds(AudioInputPicker), Bounds(ModePicker) } });
        }
        ApplyLanguage(localize, System.Globalization.CultureInfo.InvariantCulture, false);
        var other = device with { PersistentId = 77, Index = 1 };
        var duplicate = device with { Name = "Changed", Index = 2 };
        void CheckRestore(CaptureDevice[] available, long? id, string? name, CaptureDevice? expected)
        {
            var prior = new DeckLinkSettings
            {
                DeviceId = id, DeviceName = name, VideoSource = 1, AudioSource = 1, ModeSelected = true, ModeId = sd.Id
            };
            SetDevices(available, id, name, prior.VideoSource, prior.AudioSource, true, prior.ModeId);
            var saved = ExportSettings(prior);
            if (!ReferenceEquals(SelectedDevice, expected) || saved.DeviceId != (expected?.PersistentId ?? id) ||
                saved.DeviceName != (expected?.Name ?? name) || saved.VideoSource != 1 || saved.AudioSource != 1 ||
                !saved.ModeSelected || saved.ModeId != sd.Id || HasCompleteSelection != (expected != null))
                throw new InvalidOperationException("Unexpected DeckLink identity or restored route.");
            result.Add(new { selected = SelectedDevice?.Index, HasCompleteSelection, saved });
        }
        CheckRestore([device, other], null, null, device);
        CheckRestore([device, other], 77, "Old name", other);
        CheckRestore([device, other], 88, "Fixture", null);
        CheckRestore([device, other], null, "Fixture", null);
        CheckRestore([device, duplicate], 42, "Fixture", null);
        CheckRestore([other], null, "Fixture", other);
        CheckRestore([], 77, "Fixture", null);
        CheckRestore([other, device], 77, "Fixture", other);
        SetDevices(new[] { device }, 42, null, 1, 1, true, 2);
        SetFormats((uint)CapturePixelFormat.V210, (uint)CaptureAudioFormat.Pcm32, 16);
        UpdateEnabledState(true, false, null);
        if (SelectedMode?.Id != 2 || SelectedAudioChannels != 16 || !AudioChannels16Button.IsEnabled)
            throw new InvalidOperationException("DeckLink could not restore the SDI routing.");
        Snapshot();
        foreach (var pcm in new CaptureAudioFormat?[] { null, CaptureAudioFormat.Pcm16, CaptureAudioFormat.Pcm32 })
        {
            UpdateEnabledState(false, true, pcm);
            if (VideoFormat8Button.IsEnabled || !VideoFormat10Button.IsEnabled ||
                AudioFormat16Button.IsEnabled != pcm.HasValue || AudioFormat32Button.IsEnabled != (pcm == CaptureAudioFormat.Pcm32))
                throw new InvalidOperationException("Unexpected DeckLink preview depth choices.");
            Snapshot();
        }
        UpdateEnabledState(false, false, null);
        Snapshot();
        AudioInputPicker.SelectedIndex = 1;
        UpdateEnabledState(true, false, null);
        if (SelectedAudioChannels != 2 || AudioChannels8Button.IsEnabled)
            throw new InvalidOperationException("Analog input did not constrain PCM channels.");
        Snapshot();
        VideoInputPicker.SelectedIndex = 1;
        UpdateEnabledState(false, false, CaptureAudioFormat.Pcm16);
        if (DevicePicker.IsEnabled || ModePicker.IsEnabled || SelectedVideoSource?.Id != 2)
            throw new InvalidOperationException("DeckLink changed routing during preview.");
        Snapshot();
        var analogDevice = device with
        {
            AnalogCapabilities = new(true, true, true),
            VideoSources = new VideoInputSource[] { new(16, "Composite", new[] { sd }, new[] { sd }), new(8, "Component", new[] { sd }, new[] { sd }) }
        };
        SetDevices(new[] { analogDevice }, 42, null, 16, 16, true, sd.Id);
        UpdateEnabledState(true, false, null);
        RestoreAnalogSettings("Ire75", "Betacam", "Pro", true, 3.5, -4.5, false);
        void AnalogSnapshot() => result.Add(new { analog = BuildAnalogInputOptions(), video = SelectedVideoSource?.Id,
            ire = AnalogIreGroup.Visibility, component = AnalogComponentGroup.Visibility, gain = AnalogGainSlidersPanel.Visibility,
            note = AnalogGainConsumerNote.Visibility, editable = AnalogGainLeftSlider.IsEnabled, linked = AnalogAudioGainLinked });
        AnalogSnapshot();
        AnalogGainLink_Click(AnalogGainLinkButton, new RoutedEventArgs());
        AnalogGainLeftSlider.Value = 6.5;
        if (AnalogAudioGainRightDb != 6.5 || !AnalogAudioGainLinked) throw new InvalidOperationException("Linked gain mismatch.");
        AnalogSnapshot();
        AnalogGainReset_Click(AnalogGainResetButton, new RoutedEventArgs());
        AnalogSnapshot();
        VideoInputPicker.SelectedIndex = 1;
        AnalogAudioLevelPicker.SelectedItem = AnalogAudioConsumerItem;
        AnalogSnapshot();
        UpdateEnabledState(false, false, null);
        AnalogSnapshot();
        SetDevices(Array.Empty<CaptureDevice>(), null, null, null, null, false, null);
        UpdateEnabledState(true, false, null);
        if (DevicePicker.IsEnabled || HasCompleteSelection) throw new InvalidOperationException("Empty DeckLink catalog.");
        Snapshot();
        return result;
    }
}
