using System.Diagnostics;
using System.IO;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private const long IdleDeviceId = 0x7043;
    private static volatile uint fixtureMode;
    private static uint? ReadFixtureDeckLinkMode(CaptureDevice device, uint connection)
    {
        if (device.PersistentId != IdleDeviceId) return DeckLinkCapture.GetLockedVideoInputMode(device, connection);
        uint id = fixtureMode;
        return connection == 1 && id != 0 ? id : null;
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<string> fixtureSessions = new();
    private bool failFixtureRelease;
    private Func<CaptureStats> FixtureRunner(CaptureDevice device, Action<DeckLinkProgress> publish, CancellationToken stop)
    {
        var mode = device.Modes.First(m => m.Id == (deckLinkInspector.SelectedMode!.Id ?? fixtureMode));
        return () =>
        {
            fixtureSessions.Enqueue($"open {mode.Id}");
            var stats = new CaptureStats();
            publish(new(mode, stats));
            if (!stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(30))) throw new TimeoutException("Fixture release");
            fixtureSessions.Enqueue("release");
            if (failFixtureRelease) throw new InvalidOperationException("Fixture input failure");
            return stats;
        };
    }

    private VancScanResult FixtureScan(CaptureDevice device, CaptureRouting routing, uint? mode,
        AnalogInputOptions analog, IProgress<VancScanProgress> progress, CancellationToken stop)
    {
        if (device.PersistentId != IdleDeviceId)
            return DeckLinkCapture.ScanVanc(device, routing, mode, analog, progress, stop);
        stop.ThrowIfCancellationRequested();
        fixtureSessions.Enqueue("scan");
        return new(device.Modes[0], VancScanMethod.Direct, new VancScanLine[] { new(21, VancLineKind.Caption608) }, true);
    }

    internal async void CheckStudioWindow(string evidence)
    {
        async Task Until(Func<bool> condition, string stage)
        {
            File.AppendAllText(Path.Combine(evidence, "steps.log"), stage + Environment.NewLine);
            var time = Stopwatch.StartNew();
            while (!condition())
            {
                if (time.Elapsed > TimeSpan.FromSeconds(70)) throw new TimeoutException(stage);
                await Task.Delay(25);
            }
        }
        static FrameworkElement? Find(DependencyObject node, string name)
        {
            if (node is FrameworkElement element && element.Name == name) return element;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (Find(VisualTreeHelper.GetChild(node, i), name) is { } found) return found;
            return null;
        }
        Button Button(string name) => (Button)(Find(RootShell, name) ?? throw new InvalidOperationException(name));
        void Press(string name)
        {
            var button = Button(name);
            if (!button.IsEnabled) throw new InvalidOperationException("Disabled: " + name);
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button) ?? new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        }
        var geometry = new Dictionary<string, double[]>();
        var responsive = new Dictionary<string, double[]>();
        var clips = new List<string>();
        bool closeRequested = false;
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_BAD_SETTINGS") == "1")
            {
                await Until(() => settingsReady && !loading && RecordingLabelBox.IsEnabled && RootShell.ActualWidth > 0,
                    "fallback from malformed profile with editable recording label");
                var warning = (InfoBar)SettingsPage.FindName("SettingsNotice");
                if (!warning.IsOpen || warning.Title != L("ReadError") || string.IsNullOrWhiteSpace(warning.Message) ||
                    !IsDeckLinkActive || OutputPath.Text != "" || RecordingLabelBox.Text != "")
                    throw new InvalidDataException($"Profile read failure: {warning.Title}, {warning.Message}");
                var readTitle = warning.Title;
                RecordingLabelBox.Text = "Recovered settings";
                SavePendingSettings(synchronous: true);
                // The background save can be replacing the file during this poll.
                await Until(() => !warning.IsOpen &&
                    CaptureSettingsStore.LoadForStartup() is ({ RecordingLabel: "Recovered settings" }, null),
                    "replace invalid settings with operator edit");
                File.WriteAllText(Path.Combine(evidence, "read.json"), JsonSerializer.Serialize(new { readTitle, label = RecordingLabelBox.Text }));
                return;
            }
            await Until(() => settingsReady && IsTestSignalActive && RootShell.ActualWidth > 0, "configured test source");
            if (Environment.GetEnvironmentVariable("CAPTURERACK_ENCODING_RESTART") is { } phase)
            {
                StudioWindowContract.CheckEncodingRestart(OutputStorageCard, phase == "save",
                    Environment.GetEnvironmentVariable("CAPTURERACK_LEGACY_ENCODING") == "1");
                File.WriteAllText(Path.Combine(evidence, phase + ".json"), JsonSerializer.Serialize(ReadRecordingEncoding()));
                return;
            }
            if (Environment.GetEnvironmentVariable("CAPTURERACK_CLOSE_QC_FILE") is { } closeFile)
            {
                _ = RunMediaQcFileAsync(closeFile);
                if (qcStop == null) throw new InvalidOperationException("The file check did not start.");
                return; // The normal fixture close posts WM_CLOSE while the file is being checked.
            }
#if STUDIO_MEDIA_QC_CHECK
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_MEDIA_QC") is { Length: > 0 } mediaDevice)
            {
                closeRequested = await CheckMediaRecordingQcAsync(evidence, mediaDevice, Press, Until);
                return;
            }
#endif
            if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_FIREWIRE") == "1")
            {
                SelectBackendModule("windows.firewire", false);
                OutputPath.Text = evidence;
                await FireWireWindowContract.Run(evidence, fireWireView, (ComboBox)fireWireView.FindName("DevicePicker"),
                    OutputStorageCard.RecordingEncodingPanel, PreviewHudPill, () => Press("StartButton"), () => Press("RecordButton"),
                    () => RecordButton.IsEnabled, Until);
                return;
            }
#if STUDIO_CARD_CHECK
            if (Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_CARD") is { Length: > 0 } card)
            {
                closeRequested = await CheckPhysicalDeckLinkAsync(evidence, card, Press, Until);
                return;
            }
#endif
            AppWindow.Move(new Windows.Graphics.PointInt32(80, 80));
            await Task.Delay(300);
            if (Environment.GetEnvironmentVariable("CAPTURERACK_CAPTURE_LAYOUT") == "1")
            {
                await StudioWindowContract.CaptureWorkspaceAsync(this, RootShell, evidence, "test-signal", button => Press(button.Name));
                SelectBackendModule("windows.signalcapture", persist: false);
                await Until(() => CanOpenRfPlayback, "RF playback source");
                await StudioWindowContract.CaptureWorkspaceAsync(this, RootShell, evidence, "rf-file", button => Press(button.Name));
                var devices = (ComboBox)StudioWindowContract.FindVisible(RootShell, "DeviceBox")!;
                var receiverChoice = devices.Items.OfType<object>().FirstOrDefault(item =>
                    item.GetType().GetProperty("Label")?.GetValue(item)?.ToString()?.Contains("Domesday", StringComparison.OrdinalIgnoreCase) == true);
                if (receiverChoice != null)
                {
                    devices.SelectedItem = receiverChoice;
                    await StudioWindowContract.CaptureWorkspaceAsync(this, RootShell, evidence, "rf-receiver", button => Press(button.Name));
                }
                return;
            }
            var captions = new List<object>();
            var originalCulture = settingsCulture;
            var originalMode = scopeWaveformMode;
            var originalScale = scopeLumaScale;
            // Drive the real controls once before checking localized axis labels.
            foreach (var (button, mode, scale) in new[]
            {
                ("ScopeLumaBtn", VideoScopeWaveformMode.Luma, originalScale),
                ("ScopeScaleCodeBtn", VideoScopeWaveformMode.Luma, ScopeLumaScaleMode.Code),
                ("ScopeParadeBtn", VideoScopeWaveformMode.RgbParade, ScopeLumaScaleMode.Code),
                ("ScopeScaleIreBtn", VideoScopeWaveformMode.RgbParade, ScopeLumaScaleMode.Ire),
                ("ScopeLumaBtn", VideoScopeWaveformMode.Luma, ScopeLumaScaleMode.Ire),
                ("ScopeScaleCodeBtn", VideoScopeWaveformMode.Luma, ScopeLumaScaleMode.Code)
            })
            {
                Press(button);
                await Until(() => scopeWaveformMode == mode && scopeLumaScale == scale, button);
            }
            foreach (var language in new[] { "en", "zh-Hans", "zh-Hant", "ja" })
            foreach (var mode in Enum.GetValues<VideoScopeWaveformMode>())
            foreach (var scale in Enum.GetValues<ScopeLumaScaleMode>())
            foreach (var (bits, input, lost, fraction) in new (int, int, bool, double?)[]
                { (8, 8, false, 0), (10, 10, false, .049), (10, 8, false, .05), (8, 8, true, 0), (8, 8, false, null) })
            {
                settingsCulture = System.Globalization.CultureInfo.GetCultureInfo(language);
                scopeWaveformMode = mode;
                scopeLumaScale = scale;
                RenderScopeLabels(new VideoScopes([], [], lost)
                    { LumaScaleBits = bits, InputBits = input, LumaOutsideLegalFraction = fraction });
                captions.Add(new { language, mode, scale, bits, input, lost, fraction,
                    text = LumaCard.LumaScaleDescription.Text, status = LumaCard.ScopeStatus.Text,
                    color = ((SolidColorBrush)LumaCard.ScopeStatus.Foreground).Color.ToString(),
                    name = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(WaveformPlot) });
            }
            settingsCulture = originalCulture;
            scopeWaveformMode = originalMode;
            scopeLumaScale = originalScale;
            RefreshLocalizedMonitoring();
            File.WriteAllText(Path.Combine(evidence, "scope-labels.json"), JsonSerializer.Serialize(captions));
            // The baseline can predate meter endpoint feedback. Exercise the same shared control when available.
            if (StereoMeter.GetType().GetMethod("ShowSpeakerStatus") is { } showSpeaker)
            {
                var tips = new List<string>();
                foreach (var state in Enum.GetValues<CaptureRack.Audio.SpeakerPlaybackState>())
                foreach (bool enabled in new[] { true, false })
                foreach (var language in new[] { "en", "zh-Hans", "zh-Hant", "ja" })
                {
                    settingsCulture = System.Globalization.CultureInfo.GetCultureInfo(language);
                    StereoMeter.ApplyLanguage(L, settingsCulture);
                    showSpeaker.Invoke(StereoMeter, [enabled, 1d, state]);
                    var label = !enabled ? "SpeakerMuted" : state switch
                    {
                        CaptureRack.Audio.SpeakerPlaybackState.Playing => "SpeakerPlaying",
                        CaptureRack.Audio.SpeakerPlaybackState.Connecting => "SpeakerConnecting",
                        CaptureRack.Audio.SpeakerPlaybackState.Unavailable => "SpeakerUnavailable",
                        _ => "WaitingPreview"
                    };
                    var tip = ToolTipService.GetToolTip(StereoMeter) as string;
                    if (tip != L(label) || tip == label) throw new InvalidDataException($"Speaker feedback {language}/{label}: {tip}");
                    tips.Add(tip!);
                }
                settingsCulture = originalCulture;
                RefreshLocalizedMonitoring();
                File.WriteAllText(Path.Combine(evidence, "speaker-status.json"), JsonSerializer.Serialize(tips));
            }
            var headers = new List<object>();
            foreach (var language in new[] { "en", "zh-Hans", "zh-Hant", "ja" })
            {
                settingsCulture = System.Globalization.CultureInfo.GetCultureInfo(language);
                void ReadHeader(SplitSecondaryInstrument panel)
                {
                    UpdateSecondaryInstrumentHeader(panel);
                    headers.Add(new { language, panel, title = InstrumentDeck.SecondaryInstrumentTitle.Text,
                        subtitle = InstrumentDeck.SecondaryInstrumentSubtitle.Text });
                }

                ReadHeader(SplitSecondaryInstrument.Vector);
                visibleAudio = null;
                ReadHeader(SplitSecondaryInstrument.Spectrum);
                foreach (int channels in new[] { 2, 5, 8 })
                foreach (var testRoute in new[] { CaptureRack.Audio.AudioMonitorRoute.Pair(1), CaptureRack.Audio.AudioMonitorRoute.Pair(7),
                    CaptureRack.Audio.AudioMonitorRoute.Downmix })
                {
                    visibleAudio = new(0, 0, 0, 0, null, null) { SampleRate = 44100, SampleBits = 32, ChannelCount = channels };
                    audioMonitorRoute = testRoute;
                    ReadHeader(SplitSecondaryInstrument.Spectrum);
                }
                foreach (var (count, losses, duration) in new[] { (0, 0, 0), (2, 0, 0), (3, 1, 0), (4, 1, 40), (0, 0, 1250) })
                {
                    visibleEvents = Enumerable.Repeat(new CaptureEvent(TimeSpan.Zero, "test"), count).ToArray();
                    visibleSignalLossCount = losses;
                    visibleSignalLossDuration = TimeSpan.FromMilliseconds(duration);
                    ReadHeader(SplitSecondaryInstrument.Events);
                }
            }
            settingsCulture = originalCulture;
            ResetMonitoring();
            File.WriteAllText(Path.Combine(evidence, "instrument-captions.json"), JsonSerializer.Serialize(headers));
            var pairPicker = (ComboBox)monitorOptionsBar.GetType().GetField("AudioMonitorRoutePicker",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(monitorOptionsBar)!;
            var surround = new CaptureRack.Audio.StereoLevels(0, 0, 0, 0, null, null)
            {
                ChannelCount = 8, ChannelLayout = CaptureRack.Audio.AudioChannelLayout.Surround71,
                ChannelPeaks = new double[] { 0, 0, 0, 0, 0, 0.25, 0, 0 }
            };
            for (int n = 0; n < MultiChannelMeterPolicy.DefaultAttackFrames; n++) ShowAudioMonitoring(surround);
            if (((ComboBoxItem)pairPicker.Items[2]).Content is string earlyLabel && earlyLabel.EndsWith("●", StringComparison.Ordinal))
                throw new InvalidDataException("Repainting a retained report advanced the activity threshold.");
            for (int n = 0; n < MultiChannelMeterPolicy.DefaultAttackFrames; n++) ShowAudioMonitoring(surround with { });
            var pairLabels = pairPicker.Items.OfType<ComboBoxItem>().Take(4).Select(item => (string)item.Content).ToArray();
            if (!pairLabels.Select(name => name.EndsWith("●", StringComparison.Ordinal)).SequenceEqual(new[] { true, false, true, false }) ||
                !pairLabels[0].Contains("(L/R)", StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected measured surround pairs: " + string.Join(", ", pairLabels));
            ResetMonitoring();
            ShowAudioMonitoring(surround with { ChannelPeaks = new double[8] });
            if (pairPicker.Items.OfType<ComboBoxItem>().Skip(1).Any(item => ((string)item.Content).EndsWith("●", StringComparison.Ordinal)))
                throw new InvalidDataException("The previous input left active pairs in the route menu.");
            ResetMonitoring();
            var profiles = new List<object>();
            var initialProfile = ReadRecordingEncoding(savePreference: true);
            await StudioWindowContract.CheckEncodingPresetsAsync(OutputStorageCard, button => Press(button.Name), Until);
            foreach (var legacy in new CaptureRack.Recording.RecordingEncoding?[] { null,
                new(CaptureRack.Recording.RecordingOutput.Ffv1), new(CaptureRack.Recording.RecordingOutput.H264),
                new(CaptureRack.Recording.RecordingOutput.Native, AudioCodec: CaptureRack.Recording.RecordingAudioCodec.Pcm) })
            {
                RestoreRecordingEncoding(legacy);
                profiles.Add(new { legacy, saved = ReadRecordingEncoding(savePreference: true), active = ReadRecordingEncoding() });
            }
            RecordingOutputPicker.SelectedIndex = 1;
            VideoCodecPicker.SelectedIndex = -1;
            profiles.Add(new { emptySelection = ReadRecordingEncoding() });
            foreach (var video in Enum.GetValues<CaptureRack.Recording.RecordingOutput>())
            foreach (var audio in Enum.GetValues<CaptureRack.Recording.RecordingAudioCodec>())
            {
                RestoreRecordingEncoding(new(video, 15000, "4.1", true, audio));
                UpdateRecordingFilenamePreview();
                var capacity = GetRecordingCapacity(50UL << 30, TestSignal.Mode, null).Format(L, settingsCulture);
                profiles.Add(new { video, audio, capacity.Inspector, capacity.Footer, filename = RecordingFilenamePreview.Text,
                    saved = ReadRecordingEncoding(savePreference: true),
                    active = ReadRecordingEncoding(), videoVisible = VideoCodecPanel.Visibility.ToString(),
                    audioVisible = AudioCodecPanel.Visibility.ToString(), parameters = RecordingEncoderParameters.Visibility.ToString(),
                    options = AudioCodecPicker.Items.Cast<ComboBoxItem>().Select(x => new { x.Content, x.IsEnabled }).ToArray() });
            }
            RestoreRecordingEncoding(initialProfile);
            File.WriteAllText(Path.Combine(evidence, "profiles.json"), JsonSerializer.Serialize(profiles));
            foreach (var name in new[] { "TitleBarGrid", "CaptureModeButton", "QcModeButton", "StageGrid", "InspectorPanel", "CaptureFooter", "StartButton", "RecordButton" })
            {
                var element = Find(RootShell, name)!;
                var xy = element.TransformToVisual(RootShell).TransformPoint(new Point());
                geometry[name] = [xy.X, xy.Y, element.ActualWidth, element.ActualHeight];
            }
            // Physical client bounds can differ with display scale. Resize the same window,
            // wait for its effective width to settle and compare the resulting UI with baseline.
            if (Environment.GetEnvironmentVariable("CAPTURERACK_SETTINGS_CHECK") != "1")
            {
                var original = AppWindow.Size;
                var originalWidth = RootShell.ActualWidth;
                var chrome = new List<object>();
                foreach (var width in new[] { 1280, 1110, 1040, 1036, 830, 820, 816, 760, 756, 740, 650, 620, 616, 580, 820 })
                {
                    var pixels = (int)Math.Round((width - originalWidth) * RootShell.XamlRoot.RasterizationScale);
                    AppWindow.Resize(new Windows.Graphics.SizeInt32(original.Width + pixels, original.Height));
                    await Until(() => Math.Abs(RootShell.ActualWidth - width) <= 2, "resize " + width);
                    RootShell.UpdateLayout();
                    chrome.Add(StudioWindowContract.MeasureChrome(RootShell, TitleBarGrid));
                    if (width is not (1110 or 830 or 740 or 650)) continue;
                    responsive[width.ToString(System.Globalization.CultureInfo.InvariantCulture)] =
                        [RootShell.ActualWidth, StageGrid.ActualWidth, (double)InspectorPanel.Visibility,
                         CaptureFooter.ActualHeight, StartButton.ActualWidth, RecordButton.ActualWidth];
                }
                File.WriteAllText(Path.Combine(evidence, "chrome.json"), JsonSerializer.Serialize(chrome));
                StudioWindowContract.CheckRootShortcuts(RootShell, hasSettingsBack: false);
                var bindings = RootShell.KeyboardAccelerators.Select(key => new
                {
                    key = key.Key.ToString(), modifiers = key.Modifiers.ToString(), key.IsEnabled
                }).ToArray();
                var inspectorStates = new List<object>();
                foreach (var width in new[] { 1179, 1180, 1181 })
                {
                    var pixels = (int)Math.Round((width - originalWidth) * RootShell.XamlRoot.RasterizationScale);
                    AppWindow.Resize(new Windows.Graphics.SizeInt32(original.Width + pixels, original.Height));
                    await Until(() => Math.Abs(RootShell.ActualWidth - width) < 0.55, "inspector threshold " + width);
                    await StudioWindowContract.CheckInspectorKeysAsync(RootShell, InvokeStudioShortcut, Until);
                    foreach (var action in new[] { "initial", "toggle", "restore" })
                    {
                        if (action != "initial")
                        {
                            var previous = InspectorPanel.Visibility;
                            Press("ToggleInspectorButton");
                            await Until(() => previous != InspectorPanel.Visibility, "inspector " + action);
                        }
                        RootShell.UpdateLayout();
                        inspectorStates.Add(new { width, action, effectiveWidth = RootShell.ActualWidth,
                            visible = InspectorPanel.Visibility.ToString(), column = Grid.GetColumn(InspectorPanel),
                            scrim = WorkspacePage.InspectorScrim.Visibility.ToString(), pin = PinInspectorButton.Visibility.ToString() });
                    }
                }
                File.WriteAllText(Path.Combine(evidence, "interactions.json"), JsonSerializer.Serialize(new { bindings, inspectorStates }));
                AppWindow.Resize(original);
                await Until(() => Math.Abs(RootShell.ActualWidth - originalWidth) <= 1, "restore width");
            }
            var previousBackend = activeModule.Descriptor.BackendId;
            SelectBackendModule("windows.audio", persist: false);
            await StudioWindowContract.CheckUnavailableSourceAsync(RootShell, button => Press(button.Name), evidence);
            var sourceCheck = RunMediaQcFileAsync(Path.Combine(evidence, "fixtures", "clean.mov"));
            foreach (var cancelling in new[] { false, true })
            {
                if (cancelling) CancelActiveQc();
                RenderSourceRackList();
                if (qcStop?.IsCancellationRequested != cancelling || TitleBarGrid.SourceRackLockNotice.Visibility != Visibility.Visible)
                    throw new InvalidDataException("The native source rack did not report the foreground check.");
                SelectBackendModule(previousBackend, persist: false);
                if (activeModule.Descriptor.BackendId != "windows.audio")
                    throw new InvalidDataException("The native source changed during a foreground check.");
            }
            await sourceCheck;
            SelectBackendModule(previousBackend, persist: false);
            if (activeModule.Descriptor.BackendId != previousBackend || TitleBarGrid.SourceRackLockNotice.Visibility != Visibility.Collapsed)
                throw new InvalidDataException("The native source rack stayed locked after the foreground check.");
            Press("QcModeButton");
            await Until(() => QcCenterPage.Visibility == Visibility.Visible, "QC navigation");
            Press("OpenSettingsButton");
            await Until(() => StudioWindowContract.FindVisible(SettingsPage, "AudioOutputPicker") != null, "render settings page");
            await StudioWindowContract.CheckSettingsAsync(this, SettingsPage, evidence, button => Press(button.Name));
            var notice = (InfoBar)SettingsPage.FindName("SettingsNotice");
            var originalLabel = RecordingLabelBox.Text;
            var profilePath = Path.Combine(evidence, "settings.json");
            SavePendingSettings(synchronous: true);
            object inspectorWarning;
            string failureTitle;
            using (File.OpenRead(profilePath))
            {
                RecordingLabelBox.Text = "held settings write";
                SavePendingSettings();
                await Until(() => notice.IsOpen && notice.Title == L("SaveError"), "settings writer reports a held file");
                if (string.IsNullOrWhiteSpace(notice.Message) || CaptureSettingsStore.Load().RecordingLabel == RecordingLabelBox.Text)
                    throw new InvalidDataException("The held settings file changed or its failure detail was empty.");
                failureTitle = notice.Title;
                Press("BackButton");
                await Until(() => QcCenterPage.Visibility == Visibility.Visible, "return to QC from failed save");
                Press("CaptureModeButton");
                if (InspectorPanel.Visibility != Visibility.Visible) Press("ToggleInspectorButton");
                await Until(() => StudioWindowContract.FindVisible(RootShell, "InspectorNoticeText") != null, "show capture inspector warning");
                inspectorWarning = StudioWindowContract.ReadInspectorWarning(RootShell, notice.Message);
            }
            RecordingLabelBox.Text = "retry settings write";
            SavePendingSettings();
            SavePendingSettings(synchronous: true);
            string? durableLabel = null;
            bool RetryPublished()
            {
                if (notice.IsOpen) return false;
                try { durableLabel = CaptureSettingsStore.Load().RecordingLabel; }
                catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { return false; }
                return durableLabel == "retry settings write";
            }
            await Until(RetryPublished,
                "settings writer publishes the retry after release");
            if (durableLabel != RecordingLabelBox.Text) throw new InvalidDataException("Settings retry was lost.");
            File.WriteAllText(Path.Combine(evidence, "settings-recovery.json"), JsonSerializer.Serialize(new { failureTitle, durableLabel, inspectorWarning }));
            RecordingLabelBox.Text = originalLabel;
            SavePendingSettings(synchronous: true);
            if (StudioWindowContract.FindVisible(RootShell, "InspectorNotice") != null)
                throw new InvalidDataException("The recovered capture inspector retained the warning.");
            var originalFolder = OutputPath.Text;
#if !STUDIO_STORAGE_MONITOR
            var originalMeasurement = (checkedFolder, diskSpace);
#endif
            var storageViews = new List<object>();
            foreach (var (state, freeGiB) in new[] { ("empty", -1), ("checking", -1), ("offline", -1),
                ("normal", 50), ("caution", 10), ("danger", 2) })
            {
                OutputPath.Text = state == "empty" ? "" : evidence;
#if STUDIO_STORAGE_MONITOR
                ShowStorageStatus(null, null, new(state == "checking" ? null : OutputPath.Text,
                    freeGiB < 0 ? null : ((ulong)freeGiB << 30, 100UL << 30)));
#else
                checkedFolder = state == "checking" ? null : OutputPath.Text;
                diskSpace = freeGiB < 0 ? null : ((ulong)freeGiB << 30, 100UL << 30);
                ShowStorageStatus(null, null);
#endif
                var bar = OutputStorageCard.InspectorStorageBar;
                var footerBar = FooterRightCluster.FooterStorageBar;
                bool visible = bar.Visibility == Visibility.Visible;
                if (bar.Visibility != footerBar.Visibility || visible != (freeGiB >= 0) ||
                    (visible && (Math.Abs(bar.Value - (100 - freeGiB)) > 0.001 || footerBar.Value != bar.Value)))
                    throw new InvalidDataException($"Incorrect storage meters in {state}.");
                string path = OutputPath.Text;
                var caption = OutputStorageCard.InspectorStorageStatus.Text;
                string tooltip = (string)ToolTipService.GetToolTip(FooterRightCluster.FooterStorageButton);
                if (tooltip != (path.Length == 0 ? caption : $"{path}\n{caption}"))
                    throw new InvalidDataException($"Incorrect storage tooltip in {state}.");
                storageViews.Add(new { state, caption, footer = FooterRightCluster.StorageStatus.Text, visible,
                    percent = visible ? bar.Value : (double?)null,
                    color = visible ? ((Microsoft.UI.Xaml.Media.SolidColorBrush)bar.Foreground).Color.ToString() : null });
            }
            File.WriteAllText(Path.Combine(evidence, "storage-views.json"), JsonSerializer.Serialize(storageViews));
            OutputPath.Text = originalFolder;
#if !STUDIO_STORAGE_MONITOR
            (checkedFolder, diskSpace) = originalMeasurement;
#endif
            UpdateConfigurationStatus();
            Press("QcModeButton");
            await Until(() => QcCenterPage.Visibility == Visibility.Visible, "restore QC navigation after recovery");
            Press("OpenSettingsButton");
            await Until(() => SettingsPage.Visibility == Visibility.Visible, "restore settings navigation after recovery");
            Press("BackButton");
            await Until(() => QcCenterPage.Visibility == Visibility.Visible, "settings returns to QC");
            var settings = new List<object>();
            foreach (var theme in new[] { "Dark", "System", "Light" })
            foreach (var language in new[] { "en", "ja", "zh-Hans", "zh-Hant" })
            {
                SettingsPage.SyncSelections(theme, language, "Split", "Off", false, "Auto", "Auto");
                string? Choice(string name) => (((ComboBox)SettingsPage.FindName(name)).SelectedItem as ComboBoxItem)?.Tag as string;
                if (Choice("ThemePicker") != theme || Choice("LanguagePicker") != language)
                    throw new InvalidOperationException("Settings selection failed");
                settings.Add(new { theme, language });
            }
            var reports = new List<object>();
            foreach (var file in new[] { "clean.mov", "continuity.ts", "truncated.dv", "missing.ts", "missing.dv" })
            {
                var path = Path.Combine(evidence, "fixtures", file);
                string[] stages = Path.GetExtension(file) switch
                {
                    ".mov" => [L("QcStarting"), L("QcInspecting"), L("QcDecoding"), L("QcAnalyzing")],
                    ".ts" => [L("TsChecking")],
                    _ => [L("DvChecking")]
                };
                await StudioWindowContract.CheckQcStagesAsync(FooterRightCluster.FooterQcStageText, stages, () => RunMediaQcFileAsync(path));
                var entry = QcCenterPage.DisplayedEntry ?? throw new InvalidOperationException(file);
                if (entry.FilePath != path || qcHistory.Find(entry.Id) == null) throw new InvalidOperationException(file);
                var footer = FooterRightCluster;
                var badge = footer.QcResultsButton;
                var qcBadge = new { label = footer.QcResultsLabel.Text,
                    fill = ((SolidColorBrush)footer.QcResultsDot.Fill).Color.ToString(),
                    background = ((SolidColorBrush)badge.Background).Color.ToString(),
                    border = ((SolidColorBrush)badge.BorderBrush).Color.ToString() };
                if (file.StartsWith("missing.", StringComparison.Ordinal) &&
                    (entry.Severity != TelemetrySeverity.Danger || entry.TitleKey != (file == "missing.ts" ? "TsCheckFailed" : "DvCheckFailed") ||
                     string.IsNullOrWhiteSpace(entry.Summary) || entry.TsReport != null || entry.DvReport != null))
                    throw new InvalidOperationException("Missing file did not produce a failed QC entry: " + file);
                reports.Add(new { file, qcBadge, entry.TitleKey, Summary = entry.Summary.Replace(path, file, StringComparison.Ordinal),
                    entry.Severity, entry.Warnings, entry.Kind,
                    frames = entry.MovResult?.DecodedVideoFrames, samples = entry.MovResult?.DecodedAudioSampleFrames,
                    ts = entry.TsReport?.Analysis, dv = entry.DvReport?.Analysis,
                    canCheck = QcCenterPage.CanCheckFile, cancel = QcCenterPage.IsCancelVisible });
            }
            File.WriteAllText(Path.Combine(evidence, "configuration.json"), JsonSerializer.Serialize(new { settings, reports }));
            if (Environment.GetEnvironmentVariable("CAPTURERACK_SETTINGS_CHECK") == "1") return;
            Press("CaptureModeButton");
            await Until(() => WorkspacePage.Visibility == Visibility.Visible, "capture navigation");
            StudioWindowContract.CheckPlaceholder(PreviewPlaceholder, true, false,
                L("WaitingPreview"), L("PreviewBeforeRecording"), L("StartPreview"));
            StudioWindowContract.CheckCommandHint(CaptureCommands, "RecordButton", L("PreviewBeforeRecording"));
            if (InvokeStudioShortcut(CaptureRack.Monitoring.Session.StudioShortcut.Record))
                throw new InvalidOperationException("Recording shortcut accepted before preview.");
            Press("PlaceholderStartButton");
            await Until(() => previewFrame != null && RecordButton.IsEnabled, "live picture");
            StudioWindowContract.CheckMonitorBindings(monitorOptionsBar, SettingsPage, () => audioMonitorVolume, InvokeStudioShortcut);
            StudioWindowContract.CheckPlaceholder(PreviewPlaceholder, false, false);
            SetSafeArea(true);
            SetNtsc480Guide(true);
            RootShell.UpdateLayout();
            var reference = CaptureRack.Monitoring.Video.PreviewRaster.Ntsc486Reference;
            StudioWindowContract.CheckPictureGuides(PreviewImage, PreviewSurface.Width, PreviewSurface.Height, reference, true, true);
            SetPreviewFullscreen(true);
            try
            {
                await Until(() => fullscreenWindow?.Transport.IsLoaded == true, "live fullscreen commands");
                var liveImage = fullscreenWindow!.PreviewImageControl;
                var liveLayers = (FrameworkElement)liveImage.Parent;
                var liveSurface = (Border)((FrameworkElement)liveLayers.Parent).Parent;
                liveSurface.UpdateLayout();
                StudioWindowContract.CheckPictureGuides(liveImage, liveSurface.Width, liveSurface.Height, reference, true, true);
                StudioWindowContract.CheckCommandHint(CaptureCommands, "RecordButton", null);
                StudioWindowContract.CheckCommandHint(fullscreenWindow!.Transport, "RecordButton", null);
                var transport = fullscreenWindow!.Transport;
                if (transport.PlaybackButton.Visibility != Visibility.Collapsed || transport.ClockText.Visibility != Visibility.Collapsed ||
                    transport.StepForwardButton.Visibility != Visibility.Collapsed || transport.RecordButton.Visibility != Visibility.Visible)
                    throw new InvalidDataException("Unexpected live fullscreen controls.");
                var originalAudio = visibleAudio;
                var originalRoute = audioMonitorRoute;
                try
                {
                    foreach (var (channels, selectedRoute, expected) in new (int, CaptureRack.Audio.AudioMonitorRoute, string?)[]
                    {
                        (8, CaptureRack.Audio.AudioMonitorRoute.Pair(3), "7-8"),
                        (8, CaptureRack.Audio.AudioMonitorRoute.Downmix, L("AudioMonitorDownmixShort")),
                        (8, CaptureRack.Audio.AudioMonitorRoute.Default, null),
                        (2, CaptureRack.Audio.AudioMonitorRoute.Downmix, null)
                    })
                    {
                        visibleAudio = new CaptureRack.Audio.StereoLevels(0, 0, 0, 0, null, null) { ChannelCount = channels };
                        audioMonitorRoute = selectedRoute;
                        SyncFullscreenPreviewWindow();
                        if (transport.AudioRouteText.Visibility != (expected == null ? Visibility.Collapsed : Visibility.Visible) ||
                            expected != null && transport.AudioRouteText.Text != expected)
                            throw new InvalidDataException($"Native fullscreen route: {channels} channels, {selectedRoute}.");
                    }
                }
                finally { visibleAudio = originalAudio; audioMonitorRoute = originalRoute; }
            }
            finally { SetPreviewFullscreen(false); }
            var receiver = captureTask;
            await StudioWindowContract.CheckSplitPanelAsync(RootShell, button => Press(button.Name), Until);
            if (!ReferenceEquals(receiver, captureTask)) throw new InvalidDataException("Panel selection reopened test signal");
            var rasters = new Dictionary<string, VideoScopeRaster>();
            var instruments = new Dictionary<string, Dictionary<string, double[]>>();
            foreach (var (button, mode, expected) in new[]
            {
                ("LayoutSplitBtn", WorkspaceLayoutMode.Split, "VectorPlot"),
                ("LayoutScopesBtn", WorkspaceLayoutMode.Scopes, "WaveformPlot"),
                ("LayoutSpectrumBtn", WorkspaceLayoutMode.Spectrum, "SpectrumPlot"),
                ("LayoutEventsBtn", WorkspaceLayoutMode.Events, "EventsToolbar"),
                ("LayoutFocusBtn", WorkspaceLayoutMode.Focus, "PictureSlot")
            })
            {
                Press(button);
                await Until(() => EffectiveWorkspaceLayout == mode && StudioWindowContract.FindVisible(RootShell, expected) != null,
                    "arrange " + mode);
                RootShell.UpdateLayout();
                if (mode == WorkspaceLayoutMode.Spectrum)
                    StudioWindowContract.CheckIntermittentPcm(SpectrumBody, ShowAudioMonitoring, ResetMonitoring);
                var parts = new Dictionary<string, double[]>();
                foreach (var id in new[] { "PictureSlot", "SplitResizeHandle", "InstrumentsHost", "LumaCard",
                    "SplitRightSwitcher", "VectorPlot", "SpectrumPlot", "EventsBody", "EventsToolbar" })
                {
                    if (StudioWindowContract.FindVisible(RootShell, id) is not { } part) continue;
                    var xy = part.TransformToVisual(RootShell).TransformPoint(new Point());
                    parts.Add(id, [xy.X, xy.Y, part.ActualWidth, part.ActualHeight]);
                }
                if (mode is WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Scopes)
                {
                    await Until(() => StudioWindowContract.ShowsArrangedScopeRasters(WaveformPlot, VectorPlot),
                        "render at arranged scope dimensions in " + mode);
                    rasters.Add(mode.ToString(), visibleScopes!.Raster);
                }
                instruments.Add(mode.ToString(), parts);
                if (!ReferenceEquals(receiver, captureTask)) throw new InvalidDataException("Layout reopened test signal");
            }
            File.WriteAllText(Path.Combine(evidence, "scope-rasters.json"), JsonSerializer.Serialize(rasters));
            File.WriteAllText(Path.Combine(evidence, "instruments.json"), JsonSerializer.Serialize(instruments));

            bool checkHistory = Environment.GetEnvironmentVariable("CAPTURERACK_CHECK_REPORT_CONFLICT") == "1";
            QcSessionHistoryEntry? startedRow = null;
            void CheckOpenedRow()
            {
                if (!checkHistory) return;
                startedRow = qcHistory.Entries.Single(e => e.TitleKey == "RecordingActive");
                if (startedRow.FilePath != statusFilePath || startedRow != qcHistory.Entries[0])
                    throw new InvalidDataException("Active history does not belong to the current test signal.");
            }

            void CheckFinishedRow(string path, string? failure = null)
            {
                if (!checkHistory) return;
                var row = qcHistory.Entries.Single(e => e.FilePath == path);
                if (startedRow == null || row.Id != startedRow.Id || row.CheckedAt != startedRow.CheckedAt ||
                    qcHistory.Entries.Any(e => e.TitleKey == "RecordingActive") ||
                    (failure != null && (row.TitleKey != "RecordingFailed" || row.Summary != failure)))
                    throw new InvalidDataException("Lost or duplicated the original recording history for " + path);
            }

            async Task StallWriterAsync(string format)
            {
                // Block the existing writer hook in this fixture only. The real UI must initiate
                // the stop while the writer is still blocked, without a second button press.
                var callback = typeof(PreviewRecorder).GetField("callback",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(previewRecorder)!;
                var hook = callback.GetType().GetProperty("BeforeTestSignalWrite",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                hook.SetValue(callback, (Action)(() =>
                {
                    if (!release.Task.Wait(TimeSpan.FromSeconds(20)))
                        throw new IOException($"Timed out waiting for automatic {format} stop.");
                }));
                try
                {
                    Press("RecordButton");
                    await Until(() => recordingSession && !recordingTransition, $"start stalled {format}");
                    CheckOpenedRow();
                    await Until(() => recordingSession && recordingTransition, $"automatic {format} stop");
                    var draining = previewFrame;
                    await Until(() => previewFrame != null && !ReferenceEquals(previewFrame, draining) &&
                        previewRecorder?.ReadAudioLevels() != null && !release.Task.IsCompleted && recordingTransition, $"monitor during stalled {format} drain");
                }
                finally
                {
                    release.TrySetResult();
                    hook.SetValue(callback, null);
                }
                await Until(() => !recordingSession && !recordingTransition && RecordButton.IsEnabled, $"publish stalled {format}");
            }

            void RestoreWriterProfile(CaptureRack.Recording.RecordingEncoding profile)
            {
                // Follow the settings loader. Restoring selectors suppresses their change events.
                RestoreRecordingEncoding(profile);
                UpdateRecordingFilenamePreview();
            }

            if (checkHistory)
            {
                var original = ReadRecordingEncoding(savePreference: true);
                var folder = OutputPath.Text;
                try
                {
                    OutputPath.Text = Directory.CreateDirectory(Path.Combine(evidence, "report-conflict")).FullName;
                    RestoreWriterProfile(new(CaptureRack.Recording.RecordingOutput.Ffv1,
                        AudioCodec: CaptureRack.Recording.RecordingAudioCodec.Pcm));
                    Press("RecordButton");
                    await Until(() => recordingSession && !recordingTransition, "start report conflict clip");
                    CheckOpenedRow();
                    var target = statusFilePath!;
                    const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var writer = typeof(PreviewRecorder).GetField("recording", hidden)!.GetValue(previewRecorder)!;
                    var callback = typeof(PreviewRecorder).GetField("callback", hidden)!.GetValue(previewRecorder)!;
                    var baseline = (CaptureStats)callback.GetType().GetField("recordingBaseline", hidden)!.GetValue(callback)!;
                    Action<CaptureRack.QualityControl.NativeContainerAttempt> reserve = attempt =>
                    {
                        if (attempt.Status == CaptureRack.QualityControl.NativeContainerStatus.Selected)
                            File.WriteAllText(Path.ChangeExtension(target, attempt.Container.ToLowerInvariant()) + ".encoding.json", "prior report");
                    };
                    writer.GetType().GetEvent("ContainerAttempted", hidden)!.GetAddMethod(true)!.Invoke(writer, [reserve]);
                    await Task.Delay(500);
                    Press("RecordButton");
                    await Until(() => !recordingSession && !recordingTransition && RecordButton.IsEnabled, "late report conflict");
                    var saved = statusFilePath!;
                    var reason = statusMessage?.Invoke();
                    if (statusTitle != "RecordingFailed" || SignalStatus.Severity != InfoBarSeverity.Error ||
                        !File.Exists(saved) || reason?.Contains(saved, StringComparison.Ordinal) != true ||
                        !reason.Contains(".checkpoint.json", StringComparison.Ordinal) ||
                        !File.Exists(target + ".partial.mkv.checkpoint.json") ||
                        File.ReadAllText(saved + ".encoding.json") != "prior report" ||
                        !ReferenceEquals(receiver, captureTask))
                        throw new InvalidDataException($"Report conflict lost the recording or its diagnostics: {saved} {reason}");
                    CheckFinishedRow(saved, reason);
                    File.WriteAllText(Path.Combine(evidence, "report-conflict.json"), JsonSerializer.Serialize(new { saved, target, firstTick = baseline.AudioPackets }));
                }
                finally
                {
                    OutputPath.Text = folder;
                    RestoreWriterProfile(original);
                }
            }

            if (Environment.GetEnvironmentVariable("CAPTURERACK_CHECK_ENCODER_OVERRUN") == "1")
            {
                var original = ReadRecordingEncoding(savePreference: true);
                try
                {
                    RestoreWriterProfile(new(CaptureRack.Recording.RecordingOutput.Ffv1,
                        AudioCodec: CaptureRack.Recording.RecordingAudioCodec.Pcm));
                    await StallWriterAsync("FFV1");
                    var partial = statusFilePath!;
                    var reason = statusMessage?.Invoke();
                    if (statusTitle != "RecordingFailed" || reason?.Contains("queue filled at input frame") != true ||
                        SignalStatus.Severity != InfoBarSeverity.Error || !partial.EndsWith(".partial.mkv", StringComparison.Ordinal) ||
                        !File.Exists(partial) || !ReferenceEquals(receiver, captureTask))
                        throw new InvalidDataException($"Unexpected encoder overrun status: {statusTitle}, {reason}, {partial}");
                    CheckFinishedRow(partial, reason);
                    using var checkpoint = JsonDocument.Parse(File.ReadAllBytes(partial + ".checkpoint.json"));
                    var state = checkpoint.RootElement;
                    var frames = state.GetProperty("videoFramesToEncoder").GetInt32();
                    if (frames is not (64 or 65) || frames != state.GetProperty("audioPacketsToEncoder").GetInt32() ||
                        state.GetProperty("queueRejectedPackets").GetInt32() != 1 ||
                        state.GetProperty("queuePeakPackets").GetInt32() != 64 ||
                        state.GetProperty("error").GetString() is not { Length: > 0 } first || !reason.Contains(first, StringComparison.Ordinal))
                        throw new InvalidDataException("The encoder lost accepted pairs or its original interruption.");
                    if (await CaptureRack.Recording.LiveMatroskaRecovery.RecoverAsync(partial,
                        Path.Combine(evidence, "recovered-encoder.mkv")) <= 0)
                        throw new InvalidDataException("The interrupted encoder left no recoverable clusters.");
                }
                finally { RestoreWriterProfile(original); }
            }

            if (Environment.GetEnvironmentVariable("CAPTURERACK_CHECK_MOV_OVERRUN") == "1")
            {
                await StallWriterAsync("MOV");
                var interrupted = statusFilePath!;
                var reason = statusMessage?.Invoke();
                if (statusTitle != "RecordingFailed" || reason?.Contains("queue filled at input frame") != true ||
                    SignalStatus.Severity != InfoBarSeverity.Error || !File.Exists(interrupted))
                    throw new InvalidDataException($"Unexpected MOV overrun status: {statusTitle}, {reason}, {interrupted}");
                var held = previewFrame;
                await Until(() => previewFrame != null && !ReferenceEquals(previewFrame, held), "picture after MOV overrun");
                await Until(() => qcHistory.Entries.Any(e => e.FilePath == interrupted && e.MovResult != null) &&
                    BackgroundQcPendingCount == 0, "overrun report");
                CheckFinishedRow(interrupted);
                var failedClip = qcHistory.Entries.Single(e => e.FilePath == interrupted);
                // The worker can own one more pair than the 16 pending in the channel.
                if (!ReferenceEquals(receiver, captureTask) || failedClip.CaptureLog is not { } saved ||
                    saved.CaptureError != reason || saved.AudioPackets is not (16 or 17) ||
                    saved.ValidVideoFrames != saved.AudioPackets || saved.Expected.VideoFrames != saved.AudioPackets ||
                    failedClip.MovResult is not { } decoded || decoded.DecodedVideoFrames != saved.AudioPackets ||
                    decoded.DecodedAudioSampleFrames != saved.Expected.AudioSampleFrames)
                    throw new InvalidDataException("MOV overrun replaced the preview or misreported the saved samples.");
            }

            // Hold the candidate's QC worker until recording two is receiving samples.
            // The baseline has synchronous post-recording QC and runs the same controls without the hold.
            if (Environment.GetEnvironmentVariable("CAPTURERACK_EXPECT_BACKGROUND") == "1")
            {
                var queue = GetType().GetField("clipChecks", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(this)!;
                queue.GetType().GetMethod("Enqueue")!.Invoke(queue, [Path.Combine(evidence, "gate.mov"), (Func<Task>)(() => hold.Task)]);
            }
            var identities = new Dictionary<string, Guid>();
            bool useShortcut = false;
            void ToggleClip()
            {
                if (!useShortcut) Press("RecordButton");
                else if (!InvokeStudioShortcut(CaptureRack.Monitoring.Session.StudioShortcut.Record))
                    throw new InvalidOperationException("Recording shortcut rejected on clip two.");
            }
            Task CheckTransition(string key, Func<Task> settle) => StudioWindowContract.CheckRecordingTransitionAsync(
                (Border)Find(RootShell, "FooterFinalizingPill")!, (ProgressRing)Find(RootShell, "FooterFinalizingSpinner")!,
                (TextBlock)Find(RootShell, "FooterFinalizingText")!, L(key), ToggleClip, settle);
            for (int i = 0; i < 2; i++)
            {
                useShortcut = i == 1;
                var expectedFilename = RecordingFilenamePreview.Text;
                StudioWindowContract.CheckTestSignalRack(TitleBarGrid, L, false);
                StudioWindowContract.CheckDestination(OutputStorageCard, true, L);
                await CheckTransition("StartingRecording", () => Until(() => recordingSession && !recordingTransition, "start segment " + i));
                CheckOpenedRow();
                StudioWindowContract.CheckTestSignalRack(TitleBarGrid, L, true);
                StudioWindowContract.CheckDestination(OutputStorageCard, false, L);
                if (InvokeStudioShortcut(CaptureRack.Monitoring.Session.StudioShortcut.Preview))
                    throw new InvalidOperationException("Preview shortcut accepted during recording.");
                if (i == 1 && Environment.GetEnvironmentVariable("CAPTURERACK_EXPECT_BACKGROUND") == "1" &&
                    File.Exists(Path.ChangeExtension(clips[0], ".capture.json")))
                    throw new InvalidOperationException("Second recording failed to overlap first QC.");
                if (i == 1 && Environment.GetEnvironmentVariable("CAPTURERACK_EXPECT_BACKGROUND") == "1")
                {
                    if (FooterRightCluster.FooterQcStageText.Text != LocalFormat("ClipQcQueueRunning", 2))
                        throw new InvalidDataException("Missing background QC count while recording the second clip.");
                    // Inject only the displayed input state, while both the clip and QC worker are live.
                    var observed = liveSignal;
                    var originalTitle = SignalStatus.Title;
                    try
                    {
                        foreach (var signal in new[] { VideoSignal.NoInput, VideoSignal.Present })
                        {
                            liveSignal = signal;
                            RenderCompactStatus();
                            var expectedTitle = signal == VideoSignal.NoInput ? L("NoInputSignal") : originalTitle;
                            var locked = signal == VideoSignal.Present;
                            if (StageSignalText.Text != L(locked ? "VideoLocked" : "VideoUnlocked") ||
                                StageToolbar.StageSignalDot.Fill != ThemeBrush(locked ? "StudioSignalLockBrush" : "StudioCautionBrush") ||
                                StageSignalBadge.Background != ThemeBrush(locked ? "StudioSignalLockSoftBrush" : "StudioCautionSoftBrush"))
                                throw new InvalidDataException("Stage lock indicator did not follow the observed input.");
                            if (((TextBlock)Find(RootShell, "StatusTitleText")!).Text != expectedTitle ||
                                SignalStatus.Title != originalTitle || !recordingSession ||
                                StudioWindowContract.FindVisible(RootShell, "FooterQcActivePill") == null)
                                throw new InvalidDataException("Input warning displaced the recording or background QC");
                        }
                    }
                    finally
                    {
                        liveSignal = observed;
                        RenderCompactStatus();
                        hold.TrySetResult();
                    }
                }
                StudioWindowContract.CheckCaptureActions(RootShell, true);
                if (QcCenterPage.CanCheckFile || ((Button)QcCenterPage.FindName("RecoverMkvButton")).IsEnabled)
                    throw new InvalidDataException("Recording enabled a manual QC or recovery command.");
                bool lockedNavigation = Environment.GetEnvironmentVariable("CAPTURERACK_LOCKED_NAVIGATION") == "1";
                if (lockedNavigation)
                {
                    if (Button("QcModeButton").IsEnabled || OpenSettingsButton.IsEnabled)
                        throw new InvalidOperationException("Expected the old navigation lock.");
                }
                else if (i == 1)
                {
                    var profile = ReadRecordingEncoding();
                    await StudioWindowContract.CheckRecordingNavigationAsync(RootShell, TitleBarGrid, OutputStorageCard,
                        L, button => Press(button.Name), Until);
                    if (!recordingSession || !ReferenceEquals(receiver, captureTask) || profile != ReadRecordingEncoding())
                        throw new InvalidDataException("Navigation changed the capture session or recording profile.");
                }
                await Task.Delay(i == 0 ? 1700 : 600);
                clips.Add(statusFilePath!);
                ClipFilenameCheck.Verify(expectedFilename, clips[i]);
                Task StopClip() => CheckTransition(Path.GetExtension(clips[i]) == ".mkv" ? "StopRecording" : "FinalizingMov",
                    () => Until(() => !recordingSession && !recordingTransition && RecordButton.IsEnabled, "finish segment " + i));
                if (i == 0 && !lockedNavigation)
                    await StudioWindowContract.StopFromSettingsAsync(RootShell, button => Press(button.Name), Until, StopClip);
                else
                    await StopClip();
                StudioWindowContract.CheckTestSignalRack(TitleBarGrid, L, false);
                StudioWindowContract.CheckDestination(OutputStorageCard, true, L);
                if (Environment.GetEnvironmentVariable("CAPTURERACK_EXPECT_BACKGROUND") == "1" &&
                    (statusTitle != "RecordingSaved" || statusMessage?.Invoke() != statusFilePath))
                    throw new InvalidOperationException("The stopped clip did not display its published media path.");
                CheckFinishedRow(clips[i]);
                if (checkHistory) identities.Add(clips[i], startedRow!.Id);
                var prior = previewFrame;
                await Until(() => previewFrame != null && !ReferenceEquals(previewFrame, prior), "picture advances after stop");
                StudioWindowContract.CheckCaptureActions(RootShell, false);
                if (!ReferenceEquals(receiver, captureTask)) throw new InvalidOperationException("Preview session reopened.");
            }
            await Until(() => clips.All(path => qcHistory.Entries.Any(e => e.FilePath == path && e.MovResult != null)), "both reports");
            foreach (var path in clips)
            {
                var entry = qcHistory.Entries.Single(e => Path.GetFullPath(e.FilePath) == Path.GetFullPath(path));
                if ((checkHistory && identities[path] != entry.Id) ||
                    entry.MovResult?.Status != CaptureRack.QualityControl.QcStatus.Passed ||
                    entry.CaptureLog!.Expected.VideoFrames != entry.MovResult.DecodedVideoFrames ||
                    entry.CaptureLog.Expected.AudioSampleFrames != entry.MovResult.DecodedAudioSampleFrames ||
                    entry.CaptureLog.MissingVideoFrames != 0)
                    throw new InvalidOperationException("Invalid segment report: " + path);
            }
            Press("StartButton");
            await Until(() => captureTask == null, "preview stopped");
            var camera = new Views.DirectShowCapabilitiesView();
            var cameraEvidence = await camera.CheckFormats(L, () => InspectorSlot.Content = camera);
            File.WriteAllText(Path.Combine(evidence, "camera-formats.json"), JsonSerializer.Serialize(cameraEvidence));
            var deckLink = new Views.DeckLinkInspectorView();
            InspectorSlot.Content = deckLink;
            File.WriteAllText(Path.Combine(evidence, "decklink-routing.json"), JsonSerializer.Serialize(deckLink.CheckRouting(L)));
            // Exercise the formatter on both sides of its move from the window to the shared inspector.
            const System.Reflection.BindingFlags methods = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            object owner = deckLink.GetType().GetMethod("FormatVancScanResult", methods) == null ? this : deckLink;
            var formatScan = owner.GetType().GetMethod("FormatVancScanResult", methods)!;
            var ntsc = new VideoMode(0x6e747363, "NTSC", 720, 486, 1001, 30000, 0);
            VancScanResult[] scans = [
                new(ntsc, VancScanMethod.Direct, [], false),
                new(ntsc, VancScanMethod.Direct, [], true),
                new(ntsc, VancScanMethod.Mapping, [], true),
                new(ntsc, VancScanMethod.Mapping, (VancScanLine[])[new(12, VancLineKind.AncPacket), new(18, VancLineKind.Waveform), new(21, VancLineKind.Caption608)], true)];
            File.WriteAllText(Path.Combine(evidence, "decklink-vanc.json"),
                JsonSerializer.Serialize(scans.Select(s => (string)formatScan.Invoke(owner, [s])!)));
            deckLinkScanned = true;
            SelectBackendModule(DeckLinkBackend.BackendId, false);
            var interlaced = ntsc with { FieldDominance = 0x6c6f7772 };
            var progressive = new VideoMode(0x48703235, "HD 25p", 1920, 1080, 1, 25, 0);
            VideoMode[] available = [interlaced, progressive];
            VideoInputSource route = new(1, "SDI", available, available);
            CaptureDevice device = new(0, "Idle input fixture", "SDI", "Embedded", available, true, true,
                new[] { route }, new AudioInputSource[] { new(1, "Embedded") }, false) { PersistentId = IdleDeviceId, MaxAudioChannels = 8 };
            deckLinkInspector.SetDevices([device], IdleDeviceId, null, 1, 1, true, null);
            UpdateControls();
            var idle = new List<object>();
            SetPreviewDeinterlace("BobWeave2x");
            var previewFilter = (ComboBox)monitorOptionsBar.GetType().GetField("PreviewDeinterlacePicker", methods)!.GetValue(monitorOptionsBar)!;
            var settingsFilter = (ComboBox)SettingsPage.FindName("SettingsDeinterlacePicker");
            foreach (var expected in new VideoMode?[] { interlaced, progressive, null, interlaced })
            {
                fixtureMode = expected?.Id ?? 0;
                await Until(() => observedPreviewMode == expected, "idle input " + (expected?.Name ?? "unlocked"));
                if (captureTask != null || NtscGuideAvailable != (expected == interlaced))
                    throw new InvalidDataException("Incorrect inactive DeckLink guide or session state.");
                StudioWindowContract.CheckDeinterlace(previewFilter, settingsFilter, expected == progressive, "BobWeave2x");
                if (previewDeinterlace.ToString() != "BobWeave2x")
                    throw new InvalidDataException("Idle mode detection overwrote the preferred deinterlacer.");
                idle.Add(new { mode = observedPreviewMode?.Id, NtscGuideAvailable, previewAspectRatio, previewDeinterlaceLocked = !previewFilter.IsEnabled,
                    StartButton.IsEnabled, recordingEnabled = RecordButton.IsEnabled });
            }
            File.WriteAllText(Path.Combine(evidence, "decklink-idle.json"), JsonSerializer.Serialize(idle));
            if (InspectorPanel.Visibility != Visibility.Visible) Press("ToggleInspectorButton");
            var priorDeckLink = this.settings.DeckLink;
            var notices = new List<object>();
            foreach (string missing in new[] { "device", "video", "audio", "mode", "none" })
            {
                bool absent = missing == "device";
                var selection = priorDeckLink with
                {
                    DeviceId = IdleDeviceId, DeviceName = device.Name, VideoSource = missing == "video" ? 999u : 1u,
                    AudioSource = missing == "audio" ? 999u : 1u, ModeSelected = true,
                    ModeId = missing == "mode" ? 999u : interlaced.Id
                };
                deckLinkInspector.SetDevices(absent ? [] : [device], selection.DeviceId, selection.DeviceName,
                    selection.VideoSource, selection.AudioSource, true, selection.ModeId);
                this.settings = this.settings with { DeckLink = selection };
                UpdateConfigurationStatus();
                if (missing == "none")
                {
                    if (StudioWindowContract.FindVisible(RootShell, "InspectorNotice") != null)
                        throw new InvalidDataException("Restored input retained the missing selection warning.");
                    continue;
                }
                var expected = absent ? LocalFormat("MissingDevice", device.Name) : L("MissingSelection");
                await Until(() => StudioWindowContract.FindVisible(RootShell, "InspectorNoticeText") is TextBlock t &&
                    t.Text == expected, "missing DeckLink " + missing);
                notices.Add(new { missing, expected, style = StudioWindowContract.ReadInspectorWarning(RootShell, expected) });
            }
            this.settings = this.settings with { DeckLink = priorDeckLink };
            File.WriteAllText(Path.Combine(evidence, "decklink-notices.json"), JsonSerializer.Serialize(notices));

            var scanText = (TextBlock)deckLinkInspector.FindName("VancScanStatusText");
            var scanBanner = (Border)deckLinkInspector.FindName("VancScanStatusBanner");
            var edits = new List<object>();
            void ObserveEdit(string edit, bool retained)
            {
                if (scanText.Text != (retained ? "line 21" : "") ||
                    scanBanner.Visibility != (retained ? Visibility.Visible : Visibility.Collapsed) || captureTask != null)
                    throw new InvalidDataException($"Incorrect DeckLink scan or preview state after {edit}.");
                edits.Add(new { edit, scanText.Text, scanBanner.Visibility, deckLinkInspector.SelectedVideoFormat,
                    deckLinkInspector.SelectedAudioFormat, deckLinkInspector.SelectedAudioChannels, mode = deckLinkInspector.SelectedMode?.Id });
            }
            UpdateControls();
            deckLinkInspector.ShowVancScanStatus("line 21", scanning: false);
            var previousPcmDepth = deckLinkInspector.SelectedAudioFormat;
            Press(previousPcmDepth == CaptureRack.Audio.CaptureAudioFormat.Pcm16 ? "AudioFormat32Button" : "AudioFormat16Button");
            await Until(() => deckLinkInspector.SelectedAudioFormat != previousPcmDepth, "DeckLink PCM edit");
            ObserveEdit("audio", true);
            var priorChannels = deckLinkInspector.SelectedAudioChannels;
            Press(priorChannels == 2 ? "AudioChannels8Button" : "AudioChannels2Button");
            await Until(() => deckLinkInspector.SelectedAudioChannels != priorChannels, "DeckLink channel count edit");
            ObserveEdit("channels", true);
            var originalVideo = deckLinkInspector.SelectedVideoFormat;
            Press(originalVideo == CapturePixelFormat.Uyvy ? "VideoFormat10Button" : "VideoFormat8Button");
            await Until(() => deckLinkInspector.SelectedVideoFormat != originalVideo, "DeckLink video depth edit");
            ObserveEdit("video", false);
            deckLinkInspector.ShowVancScanStatus("line 21", scanning: false);
            var modePicker = (ComboBox)deckLinkInspector.FindName("ModePicker");
            modePicker.SelectedIndex = modePicker.SelectedIndex == 0 ? 1 : 0;
            ObserveEdit("mode", false);
            File.WriteAllText(Path.Combine(evidence, "decklink-edits.json"), JsonSerializer.Serialize(edits));

            modePicker.SelectedIndex = 1;
            var live = RunPreviewAsync();
            await Until(() => CanReopenDeckLinkPreview, "open simulated DeckLink input");
            var firstSession = captureTask;
            modePicker.SelectedIndex = 2;
            await Until(() => captureTask != firstSession && CanReopenDeckLinkPreview, "reopen after mode switch");
            var secondSession = captureTask;
            Press("VancScanButton");
            await Until(() => captureTask != secondSession && CanReopenDeckLinkPreview, "reopen after VANC scan");
            failFixtureRelease = true;
            modePicker.SelectedIndex = 1;
            await live.WaitAsync(TimeSpan.FromSeconds(10));
            if (captureTask != null || !fixtureSessions.SequenceEqual(new[]
                {
                    $"open {interlaced.Id}", "release", $"open {progressive.Id}", "release",
                    "scan", $"open {progressive.Id}", "release"
                }))
                throw new InvalidDataException("DeckLink input lifetime: " + string.Join(", ", fixtureSessions));
            File.WriteAllText(Path.Combine(evidence, "decklink-restart.json"), JsonSerializer.Serialize(fixtureSessions));
            File.WriteAllText(Path.Combine(evidence, "window.json"), JsonSerializer.Serialize(new { geometry, responsive, clips }));
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(evidence, "error.txt"), ex.ToString()); }
        finally
        {
            hold.TrySetResult();
            if (!closeRequested) RequestFixtureClose();
        }
    }
}
