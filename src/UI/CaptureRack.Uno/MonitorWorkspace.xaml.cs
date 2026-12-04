using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.Video;
using CaptureRack.Recording;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace : UserControl
{
    private global::CaptureRack.App.Controls.BroadcastMeterControl AudioPanel => CapturePage.StereoMeter;
    private Studio.StudioWorkspaceStage StageGrid => CapturePage.StageGrid;
    private Studio.StudioCaptureWorkbench Workbench => CapturePage.Workbench;
    private Studio.StudioTransportFooter TransportFooter => CapturePage.CaptureFooter;
    private Studio.StudioFooterGrid FooterLayout => CapturePage.FooterLayout;
    private Studio.StudioCaptureCommands CaptureCommands => CapturePage.CaptureCommands;
    private Studio.StudioRecordingClock ClipClock => CapturePage.RecordingClock;
    private Studio.StudioTelemetryStrip Metrics => CapturePage.Metrics;
    private Studio.StudioStatusFooter StatusFooter => CapturePage.StatusFooter;

    private Studio.StudioStageToolbar Toolbar => StageGrid.Toolbar;
    private Studio.StudioMonitorStage MonitorViewport => StageGrid.Viewport;
    private Studio.StudioInstrumentDeck InstrumentDeck => StageGrid.Deck;

    internal WorkspaceCapabilities CurrentCapabilities => camera is null ? WorkspaceCapabilities.TestSignal :
        camera is DeckLinkMonitorInput ? WorkspaceCapabilities.DeckLink :
        WorkspaceCapabilities.DecodedMedia.WithDecodedTracks(camera.HasPreview, camera.HasAudio);
    private WorkspacePresentation Presentation => new(CurrentCapabilities, false, true);
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1d / 60) };
    private Image Picture => PictureLayers.Picture;
    private TestSignalMonitorSession? session;
    private PreviewFrame? frame;
    private VideoScopes? visibleScopes;
    private StereoLevels? displayedSpectrum;
    private TestSignalEvents? displayedEvents;
    private string? filterError;
    private WorkspaceLayoutMode requestedLayout = WorkspaceLayoutMode.Focus;
    private TestSignalRecording? recording;
    private bool recordingTransition;
    private bool pickingOutput;
    private bool canRecord;
    internal event Action<double>? SplitRatioCommitted;
    internal event Action<Task<TestSignalRecording>>? RecordingStarted;
    internal event Action? SourceAvailabilityChanged;
    internal bool WritingClip => (recording != null || camera?.IsRecording == true) && !recordingTransition;
    internal bool CanSwitchSource => Scenario.IsEnabled;
    private bool presented;
    private bool stopping;
    private bool closed;

    private string inputState = "";
    private CaptureRack.Core.CaptureAudioInfo? displayedAudio;
    private TextBlock FilterWarning => PictureHud.PreviewTapeDetail;
    private long displayedPictures;
    private TextBox OutputDirectory => OutputCard.OutputPath;
    private Button ChooseDirectory => OutputCard.BrowseButton;
    private Studio.StudioOutputPicker RecordingFormat => OutputCard.RecordingOutputPicker;
    private Studio.StudioVideoPicker VideoCodec => OutputCard.VideoCodecPicker;
    private Studio.StudioAudioPicker AudioCodec => OutputCard.AudioCodecPicker;
    private TextBox VideoBitrate => OutputCard.RecordingBitrateBox;
    private TextBox VideoLevel => OutputCard.RecordingLevelBox;
    private CheckBox Deinterlace => OutputCard.RecordingDeinterlaceBox;
    internal Studio.StudioStatusFooter Footer => StatusFooter;
    private TextBlock ClipStatus => StatusFooter.StatusTitleText;
    private TextBlock CapacityText => OutputCard.InspectorStorageStatus;
    private ComboBox Scenario => TestInspector.Scenario;
    private Button PreviewButton => CaptureCommands.StartButtonPart;
    private Button RecordButton => CaptureCommands.RecordButtonPart;

    private Studio.StudioLayoutStrip LayoutStrip => Toolbar.LayoutSegmentTrack;
    internal void ApplyLayoutLanguage()
    {
        MonitorViewport.Localize(StudioLabels.Get("SplitResizeTooltip"));
        PictureHud.ShowAudio(displayedAudio, StudioLabels.Get, StudioLabels.Culture);
        LumaCard.ApplyLanguage(StudioLabels.Get);
        AudioPanel.ApplyLanguage(StudioLabels.Get, StudioLabels.Culture);
        SplitRightSwitcher.ApplyLanguage(StudioLabels.Get);
        UpdateInstrumentHeader(Presentation.Arrange(requestedLayout, splitInstrument).PanelInstrument);
        VectorBody.VectorAxes.Text = StudioLabels.Get("VectorAxes");
        EventFilters.ApplyLanguage(StudioLabels.Get);
        EventRows.Show(displayedEvents?.Events, StudioLabels.Get, StudioLabels.Culture);
        if (session is null && camera?.IsCapturing != true)
        {
            Metrics.Show(camera?.BuildLiveTelemetry(0, StudioLabels.Get, StudioLabels.Culture) ?? VideoTelemetry.IdleMetrics(StudioLabels.Get));
            Toolbar.StageSignalText.Text = inputState = StudioLabels.Get("Idle");
            if (frame == null && recording == null) ShowClipStatus(StudioLabels.Get("Idle"));
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FullScreenButton, StudioLabels.Get("PreviewFullScreen"));
        IdlePreview.PreviewPlaceholderText.Text = StudioLabels.Get("WaitingPreview");
        IdlePreview.PreviewPlaceholderHint.Text = StudioLabels.Get("PreviewBeforeRecording");
        IdlePreview.PlaceholderStartLabel.Text = StudioLabels.Get("StartPreview");
        LayoutStrip.ApplyLanguage(StudioLabels.Get);
        TestInspector.ApplyLanguage(StudioLabels.Get);
        if (scopeControlsReady) RefreshScopeAxis();
    }

    internal Studio.StudioCaptureWorkbench CaptureWorkbench => Workbench;

    private Studio.StudioPreviewHud PictureHud => MonitorViewport.MonitorPicture.PreviewHudPill;
    private Studio.StudioPreviewPlaceholder IdlePreview => MonitorViewport.MonitorPicture.PreviewPlaceholder;
    private Studio.StudioPreviewPicture PictureLayers => MonitorViewport.MonitorPicture.PictureLayers;
    private Button FullScreenButton => MonitorViewport.MonitorPicture.PreviewFullscreenButton;
    private Border PicturePanel => MonitorViewport.MonitorPicture.Housing;
    private Border PictureArea => MonitorViewport.MonitorPicture.Housing;

    internal Studio.StudioOutputCard OutputSettingsCard => OutputCard;
    internal Studio.StudioFullscreenCommands FullscreenControls => FullCommands;
    private global::CaptureRack.App.Views.FullscreenPreviewWindow? externalPreview;
    private Studio.StudioFullscreenCommands FullCommands => externalPreview?.Transport ?? FullscreenBar.Commands;

    internal void SetExternalPreview(global::CaptureRack.App.Views.FullscreenPreviewWindow? window)
    {
        externalPreview = window;
        if (window != null && frame != null)
            PaintPixels(Picture, frame.Pixels, frame.Width, frame.Height);
        window?.SetPreviewImage(Picture.Source, frame != null);
        FitPicture();
        UpdateCommands();
    }

    private Studio.StudioWaveformCard LumaCard => InstrumentDeck.LumaCard;
    private Studio.StudioVectorscope VectorBody => InstrumentDeck.VectorBody;
    private Studio.StudioSplitInstrumentPicker SplitRightSwitcher => InstrumentDeck.SplitRightSwitcher;
    private Studio.StudioSpectrumBody PcmSpectrum => InstrumentDeck.SpectrumBody;
    private Studio.StudioEventFilters EventFilters => InstrumentDeck.EventsToolbar;
    private Studio.StudioEventList EventRows => InstrumentDeck.EventsBody;
    private TextBlock LockSummary => InstrumentDeck.LockSummary;
    private TextBlock FrameSummary => InstrumentDeck.FrameSummary;

    public MonitorWorkspace()
    {
        InitializeComponent();
        MonitorViewport.MonitorPicture.FullscreenRequested += () => ToggleFullscreen?.Invoke();
        PictureArea.SizeChanged += PictureArea_SizeChanged;
        FullscreenBar.Attach(this);
        MonitorViewport.RatioCommitted += value => SplitRatioCommitted?.Invoke(value);
        PcmSpectrum.SpectrumPlot.SizeChanged += (_, _) =>
        {
            if (displayedSpectrum is { Spectrum: { } bins } levels)
            {
                PcmSpectrum.SetScale(levels.SampleRate, levels.SpectrumFloorDbfs, StudioLabels.Culture);
                PcmSpectrum.Paint(bins, levels.SpectrumFloorDbfs, true);
            }
        };
        SplitRightSwitcher.Selected += selection => { splitInstrument = selection; RefreshLayout(); };
        EventFilters.Bind(EventRows);
        FullCommands.AudioMuteButton.Click += (_, _) => ToggleSpeaker?.Invoke();
        FullCommands.ExitButton.Click += (_, _) => ToggleFullscreen?.Invoke();
        FullCommands.RecordButton.Click += Record_Click;
        FullCommands.PlaybackButton.Click += Preview_Click;
        FooterLayout.SizeChanged += (_, args) => FooterLayout.ArrangeTelemetry(CapturePage.FooterTelemetry,
            StudioShellLayout.Footer(args.NewSize.Width, false).Compact);
        AudioPanel.Loaded += (_, _) => AudioPanel.RefreshTheme();
        AudioPanel.ActualThemeChanged += (_, _) => AudioPanel.RefreshTheme();
        MonitorOptions.ApplyCapabilities(WorkspaceCapabilities.TestSignal, true, true, false);
        MonitorOptions.SetNtscGuideAvailable(true);
        MonitorOptions.SetCropLines(PreviewRaster.Ntsc486Reference.Crop);
        OutputCard.RecordingLabelBox.TextChanged += (_, _) => RefreshInputFilename();
        OutputCard.RecordingEncodingPanel.Visibility = Visibility.Visible;

        ChooseDirectory.Click += ChooseDirectory_Click;
        OutputDirectory.TextChanged += Directory_TextChanged;
        VideoBitrate.TextChanged += Directory_TextChanged;
        VideoLevel.TextChanged += Directory_TextChanged;
        RecordingFormat.SelectionChanged += RecordingFormat_SelectionChanged;
        VideoCodec.SelectionChanged += Encoding_SelectionChanged;
        AudioCodec.SelectionChanged += Encoding_SelectionChanged;
        Deinterlace.Click += Deinterlace_Click;
        OutputCard.BitratePresetAutoBtn.Click += (_, _) => VideoBitrate.Text = "";
        foreach (var button in new[] { OutputCard.BitratePreset15Btn, OutputCard.BitratePreset25Btn, OutputCard.BitratePreset50Btn })
            button.Click += (_, _) => VideoBitrate.Text = button.Tag.ToString();
        OutputCard.EnableDeinterlaceQuickButton.Click += (_, _) => { Deinterlace.IsChecked = true; UpdateCommands(); };
        IdlePreview.PlaceholderStartButton.Click += Preview_Click;
        TestInspector.ScenarioChanged += (_, _) => ScenarioChanged();
        LayoutStrip.Selected += SelectLayout_Click;
        PreviewButton.Click += Preview_Click;
        RecordButton.Click += Record_Click;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Picture, "Test signal picture");
        AudioPanel.ApplyLanguage(StudioLabels.Get, System.Globalization.CultureInfo.CurrentCulture);
        AudioPanel.MonitorRouteSelected += (_, route) => SelectRoute(route);
        LoadSpeakerPreferences();
        TestInspector.RestoreScenario(SpeakerPreferences.TestSignalScenario);
        UpdateSpeakerRoutes();
        OutputDirectory.Text = SpeakerPreferences.OutputFolder;
        OutputCard.RecordingLabelBox.Text = SpeakerPreferences.RecordingLabel;
        // TextChanged can be dispatched after a close requested in the same UI turn.
        OutputDirectory.RegisterPropertyChangedCallback(TextBox.TextProperty, SaveDestination);
        OutputCard.RecordingLabelBox.RegisterPropertyChangedCallback(TextBox.TextProperty, SaveDestination);
        ApplyPreferredLayout();
        foreach (var button in new[] { LumaCard.ScopeLumaBtn, LumaCard.ScopeParadeBtn, LumaCard.ScopeScaleIreBtn, LumaCard.ScopeScaleCodeBtn })
            button.Click += SelectScopeOption;
        Waveform.SizeChanged += Scope_SizeChanged;
        VectorPlot.SizeChanged += Scope_SizeChanged;
        scopeControlsReady = true;
        RestoreEncoding();
        spaceTimer.Tick += (_, _) => RefreshCapacity(true);
        encodingControlsReady = true;
        UpdateCommands();
        clock.Tick += Paint;
    }

    internal void SetPresented(bool visible)
    {
        presented = visible;
        if (visible) spaceTimer.Start(); else spaceTimer.Stop();
        RefreshCapacity(true);
        RefreshLayout();
        UpdateClock();
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (closed || stopping)
            return;
        if (camera is { } input)
        {
            if (input.IsCapturing) input.StopPreview();
            else if (input.CanStart) _ = StartCameraPreviewAsync(input);
            return;
        }
        if (session is { } active)
        {
            stopping = true;
            speaker?.Enabled = false;
            UpdateClock();
            UpdateCommands();
            _ = active.StopAsync(); // ObserveCompletionAsync owns completion for this run.
            return;
        }

        var scenario = TestInspector.SelectedScenario;
        speaker = new SpeakerMonitor(SpeakerBackend)
        {
            DeviceId = SpeakerPreferences.DeviceId,
            Volume = SpeakerPreferences.AudioMonitorVolume,
            Enabled = SpeakerPreferences.AudioMonitorEnabled
        };
        session = TestSignalMonitorSession.Start(scenario, speaker, SpeakerPreferences.Route);
        ApplyDisplay();
        inputState = StudioLabels.Get("StartingPreview");
        RefreshLayout();
        UpdateCommands();
        UpdateClock();
        _ = ObserveCompletionAsync(session);
    }

    private async Task ObserveCompletionAsync(TestSignalMonitorSession active)
    {
        string status = StudioLabels.Get("PreviewStopped");
        try { await active.Completion; }
        catch (Exception ex) { status = $"{StudioLabels.Get("PreviewFailed")} · {ex.GetBaseException().Message}"; }
        if (closed || !ReferenceEquals(active, session))
            return;

        session = null;
        CloseSpeaker();
        stopping = false;
        UpdateClock();
        ClearPreview();
        inputState = status;
        ShowClipStatus(status);
        UpdateCommands();
    }

    private void ClearPreview()
    {
        frame = null;
        externalPreview?.SetPreviewImage(null, false);
        displayedPictures = 0;
        PictureHud.Visibility = PictureLayers.Crop.Visibility = Visibility.Collapsed;
        visibleScopes = null;
        Picture.Source = Waveform.Source = VectorPlot.Source = null;
        RefreshScopeAxis();
        PictureLayers.Guides.Visibility = Visibility.Collapsed;
        Metrics.Show(VideoTelemetry.IdleMetrics(StudioLabels.Get));
        Toolbar.StageSignalText.Text = StudioLabels.Get("Idle");
        Toolbar.StageSignalDot.Fill = global::CaptureRack.App.StudioBrushes.Resolve(this, "StudioTextMutedBrush");
        Toolbar.StageSignalBadge.Background = global::CaptureRack.App.StudioBrushes.Resolve(this, "StudioNeutralPillBrush");
        displayedAudio = null;
        PictureHud.ShowAudio(null, StudioLabels.Get, StudioLabels.Culture);
        displayedEvents = null;
        ClearSpectrum();
        LockSummary.Text = StudioLabels.Get("PreviewStopped");
        FrameSummary.Text = "";
        EventRows.Show(null, StudioLabels.Get, StudioLabels.Culture);
        AudioPanel.Reset();
        UpdateSpeakerStatus();
        ShowFilterError(null);
    }

    private void SaveDestination(DependencyObject sender, DependencyProperty property)
    {
        var settings = SpeakerPreferences with
        {
            OutputFolder = OutputDirectory.Text.Trim(),
            RecordingLabel = OutputCard.RecordingLabelBox.Text.Trim()
        };
        if (settings == SpeakerPreferences) return;
        SpeakerPreferences = settings;
        SaveSpeakerPreferences();
    }

    internal void RememberSource(string id)
    {
        if (SpeakerPreferences.CaptureBackendId == id) return;
        SpeakerPreferences = SpeakerPreferences with { CaptureBackendId = id };
        SaveSpeakerPreferences();
    }

    private void Directory_TextChanged(object sender, TextChangedEventArgs e)
    {
        camera?.NotifyOutputFolderChanged();
        UpdateCommands();
    }

    private void RecordingFormat_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCommands();

    private async void ChooseDirectory_Click(object sender, RoutedEventArgs e)
    {
        pickingOutput = true;
        UpdateCommands();
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (!closed && folder is not null)
                OutputDirectory.Text = folder.Path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or NotImplementedException or COMException or Win32Exception)
        {
            if (!closed) ShowClipStatus($"{StudioLabels.Get("ChooseFolder")} · {ex.Message}");
        }
        finally
        {
            pickingOutput = false;
            if (!closed) UpdateCommands();
        }
    }

    private async void Record_Click(object sender, RoutedEventArgs e)
    {
        if (camera is { } input)
        {
            if (!closed && !input.IsStopping && !input.IsFinalizing && (input.IsRecording || input.CanRecord))
                await input.ToggleRecordingAsync();
            return;
        }
        if (closed || stopping || recordingTransition || session is not { } active)
            return;
        recordingTransition = true;
        UpdateCommands();
        try
        {
            if (recording is { } current)
            {
                ShowClipStatus(StudioLabels.Get("DsRecordFinalizing"), path: current.Path);
                await active.StopRecordingAsync();
            }
            else
            {
                var directory = OutputDirectory.Text;
                if (!Path.IsPathFullyQualified(directory))
                    throw new ArgumentException("Enter an absolute output folder.");
                var channels = SourceChannels;
                var encoding = SelectedEncoding().Encoding;
                var localTime = DateTime.Now;
                string label = string.IsNullOrWhiteSpace(OutputCard.RecordingLabelBox.Text) ? "TestSignal" : OutputCard.RecordingLabelBox.Text;
                var start = Task.Run(() =>
                {
                    var path = encoding.IsSoftware
                        ? Path.Combine(directory, $"{RecordingPaths.BuildPrefix(label, localTime)}_{encoding.FileTagForAudioChannels(channels)}.mkv")
                        : RecordingPaths.BuildMovPath(directory, label, localTime, "10bit-Uncompressed",
                            channels == 8 ? "16bit-8ch-PCM" : "16bit-PCM");
                    return active.StartRecording(path, encoding);
                });
                RecordingStarted?.Invoke(start);
                var handle = await start;
                if (closed) return;
                recording = handle;
                ShowClipStatus(StudioLabels.Get("RecordingActive"), path: handle.Path);
                _ = ObserveRecordingAsync(handle);
            }
        }
        catch (Exception ex)
        {
            if (!closed) ShowClipStatus($"{StudioLabels.Get("RecordingFailed")} · {ex.Message}");
        }
        finally
        {
            recordingTransition = false;
            if (!closed) UpdateCommands();
        }
    }

    private async Task ObserveRecordingAsync(TestSignalRecording handle)
    {
        string title;
        string? detail = null;
        string? path = null;
        try
        {
            var clip = await handle.Completion;
            path = clip.Path;
            detail = clip.Capture.CaptureError;
            title = StudioLabels.Get(detail == null ? "ClipSaved" : "RecordingFailed");
        }
        catch (Exception ex) { title = StudioLabels.Get("RecordingFailed"); detail = ex.Message; }
        if (closed || !ReferenceEquals(recording, handle)) return;
        recording = null;
        ShowClipStatus(title, detail, path);
        UpdateCommands();
    }

    private void ShowClipStatus(string text, string? message = null, string? path = null)
    {
        StatusFooter.SetDetails(text, message ?? "", path, showFileName: path != null);
        summaryHint = message ?? path ?? text;
        RefreshFooterSignal();
    }

    private string? summaryHint;

    private void RefreshFooterSignal() =>
        StatusFooter.ShowSignalSummary(WritingClip, frame?.NoInput == true, summaryHint, StudioLabels.Get);

    internal Action? ToggleSpeaker { get; set; }

    private void UpdateCommands()
    {
        if (CaptureCommands is null || OutputDirectory is null || !encodingControlsReady) return;
        bool receiving = session != null || camera?.IsCapturing == true;
        bool writing = recording != null || camera?.IsRecording == true;
        bool transition = recordingTransition || camera?.IsFinalizing == true;
        StatusFooter.SetRecordingTransition(transition);
        MonitorViewport.MonitorPicture.ShowRecording(writing);
        ClipClock.Update(writing);
        IdlePreview.Visibility = !receiving ? Visibility.Visible : Visibility.Collapsed;
        canRecord = camera?.CanRecord ?? (session?.CanStartRecording == true);
        var commands = new WorkspaceCommandState
        {
            Input = camera is null or DeckLinkMonitorInput ? WorkspaceInputKind.Capture : WorkspaceInputKind.Media,
            Scanning = camera is DeckLinkMonitorInput { IsScanning: true },
            FinalizingRecording = transition,
            SettingsReady = true,
            SourceReady = camera?.CanStart ?? true,
            Closing = closed,
            PreviewActive = receiving,
            PreviewReady = canRecord,
            SourceCanRecord = canRecord,
            CanRecordAudio = camera?.HasAudio ?? true,
            HasRecorder = true,
            SupportsRecording = camera?.SupportsRecording ?? true,
            PickingOutput = pickingOutput,
            RecordingActive = writing,
            RecordingTransition = transition,
            HasOutputPath = !string.IsNullOrWhiteSpace(OutputDirectory.Text),
            PreviewStop = stopping || camera?.IsStopping == true ? PreviewStopState.Stopping : PreviewStopState.Available
        }.Evaluate();
        CaptureCommands.ShowActions(StudioLabels.Get(!receiving ? "StartPreview" : "StopPreview"),
            writing ? StudioLabels.Get("StopRecording") : StudioLabels.Get("StartRecording"),
            receiving, writing, transition);
        PreviewButton.IsEnabled = commands.PreviewOrPlayback.Enabled;
        if (Scenario.IsEnabled != commands.Idle)
        {
            Scenario.IsEnabled = commands.Idle;
            SourceAvailabilityChanged?.Invoke();
        }
        var valid = UpdateEncodingControls();
        RememberEncoding();
        RefreshCapacity();
        RecordButton.IsEnabled = commands.Recording.Enabled && (writing || valid);
        OutputCard.RecordingLabelBox.IsEnabled = commands.CanChooseOutput;
        VideoCodec.IsEnabled = AudioCodec.IsEnabled = VideoBitrate.IsEnabled =
            VideoLevel.IsEnabled = Deinterlace.IsEnabled = commands.CanChooseOutput;
        OutputCard.BitratePresetAutoBtn.IsEnabled = OutputCard.BitratePreset15Btn.IsEnabled =
            OutputCard.BitratePreset25Btn.IsEnabled = OutputCard.BitratePreset50Btn.IsEnabled =
            OutputCard.EnableDeinterlaceQuickButton.IsEnabled = commands.CanChooseOutput;
        RecordingFormat.IsEnabled = OutputDirectory.IsEnabled = ChooseDirectory.IsEnabled = commands.CanChooseOutput;
        externalPreview?.SetRecordingTally(writing);
        externalPreview?.UpdatePlaceholder(IdlePreview.PreviewPlaceholderText.Text, receiving && frame == null);
        if (fullscreen || externalPreview != null)
            FullCommands.UpdateChrome(inputState, "StudioSignalLockBrush", writing, transition,
                ClipClock.RecordingElapsed.Text, writing, true, RecordButton.IsEnabled, CaptureCommands.RecordActionLabelPart.Text,
                RecordButton.Style, StudioLabels.Get("ExitPreviewFullScreen"),
                showAudioMute: CurrentCapabilities.SupportsLocalAudioMonitor, audioMonitorActive: SpeakerPreferences.AudioMonitorEnabled,
                audioMuteTooltip: StudioLabels.Get(SpeakerPreferences.AudioMonitorEnabled ? "AudioMonitorOnTooltip" : "AudioMonitorOffTooltip"), showPlaybackButton: true,
                playbackPlaying: receiving, playbackEnabled: PreviewButton.IsEnabled, playbackLabel: CaptureCommands.PreviewActionLabelPart.Text,
            switchDisplayTooltip: StudioLabels.Get("FullscreenDisplayTooltip"));

    }

    private void SelectLayout_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<WorkspaceLayoutMode>(tag, out var mode)) SelectLayout(mode);
    }

    internal void SelectLayout(WorkspaceLayoutMode mode)
    {
        requestedLayout = mode;
        RefreshLayout();
    }

    internal bool RunShortcut(StudioShortcut command)
    {
        if (command == StudioShortcut.Preview && PreviewButton.IsEnabled) Preview_Click(PreviewButton, new RoutedEventArgs());
        else if (command == StudioShortcut.Record && RecordButton.IsEnabled) Record_Click(RecordButton, new RoutedEventArgs());
        else return false;
        return true;
    }

    internal bool CanEnterFullscreen => StudioShortcutPolicy.CanEnterFullscreen(Presentation.ResolveLayout(requestedLayout), camera?.HasPreview ?? true);
    internal Action? ToggleFullscreen { get; set; }
    private bool fullscreen;

    internal void SetFullscreen(bool enabled)
    {
        if (fullscreen == enabled) return;
        fullscreen = enabled;
        FullscreenBar.SetActive(enabled);
        MonitorViewport.MonitorPicture.SetFullscreen(enabled);
        UpdateCommands();
        Toolbar.Visibility = TransportFooter.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        RefreshLayout();
    }

    private void Workspace_SizeChanged(object sender, SizeChangedEventArgs e) => RefreshLayout();

    private SplitSecondaryInstrument splitInstrument;

    private void RefreshLayout()
    {
        var layout = Presentation.Arrange(fullscreen ? WorkspaceLayoutMode.Focus : requestedLayout, splitInstrument);
        var spectrum = layout.ShowsInstruments && layout.PanelInstrument == SplitSecondaryInstrument.Spectrum;
        StageGrid.ApplyLayout(layout, SpeakerPreferences.SplitPreviewRatio);
        UpdateInstrumentHeader(layout.PanelInstrument);
        InstrumentDeck.EventDetails.Visibility = InstrumentDeck.EventsBody.Visibility;
        CapturePage.ShowMeter(Presentation, XamlRoot?.Size.Width ?? ActualWidth, rfAudio: false, fullscreen);
        if (cameraFeed != null)
        {
            cameraFeed.RenderScopes = presented && layout.ShowsLuma;
            cameraFeed.ScopeWaveformMode = SelectedScopeMode;
            cameraFeed.ScopeIreScale = IreScale;
            UpdateWaveformSize();
        }
        if (session is { } active)
        {
            active.SetScopeDisplayMode(SelectedScopeMode, IreScale);
            active.RenderScopes = presented && layout.ShowsLuma;
            active.RenderSpectrum = presented && spectrum;
            if (!active.RenderSpectrum && displayedSpectrum is not null)
                ClearSpectrum();
            UpdateWaveformSize();
        }
    }

    internal global::CaptureRack.App.Controls.PreviewMonitorOptionsBar Options => MonitorOptions;

    internal void SetDisplayPreferences(UnoSpeakerPreferences preferences)
    {
        bool layoutChanged = SpeakerPreferences.WorkspaceLayout != preferences.WorkspaceLayout ||
            SpeakerPreferences.SplitPreviewRatio != preferences.SplitPreviewRatio;
        SpeakerPreferences = preferences;
        if (layoutChanged) ApplyPreferredLayout();
        ApplyDisplay();
        SaveSpeakerPreferences();
    }

    private void ApplyPreferredLayout()
    {
        if (Enum.TryParse<WorkspaceLayoutMode>(SpeakerPreferences.WorkspaceLayout, out var layout))
            requestedLayout = layout;
        RefreshLayout();
    }

    internal void ApplyDisplay()
    {
        var display = StudioPreviewDisplay.From(SpeakerPreferences);
        session?.SetPreviewDisplay(display.Deinterlace, display.Matrix);
        if (cameraFeed != null)
        {
            cameraFeed.DeinterlaceMode = display.Deinterlace;
            cameraFeed.ColorMatrix = display.Matrix;
        }
        PictureLayers.Guides.Visibility = frame != null && SpeakerPreferences.ShowSafeArea ? Visibility.Visible : Visibility.Collapsed;
        FitPicture();
    }

    private void PictureArea_SizeChanged(object sender, SizeChangedEventArgs e) => FitPicture();

    private void FitPicture()
    {
        if (PictureLayers == null) return;
        var idleMode = (camera as DeckLinkMonitorInput)?.PictureMode;
        var aspect = PreviewGeometry.DisplayAspectRatio(StudioPreviewDisplay.From(SpeakerPreferences).Aspect,
            frame?.Width ?? idleMode?.Width ?? 0, frame?.Height ?? idleMode?.Height ?? 0, frame?.DisplayAspectRatio ?? 0);
        var bounds = PreviewGeometry.FitSurface(PictureArea.ActualWidth, PictureArea.ActualHeight, aspect, fullscreen ? 0 : 14);
        MonitorViewport.MonitorPicture.PreviewSurface.Width = bounds.Width;
        MonitorViewport.MonitorPicture.PreviewSurface.Height = bounds.Height;
        var raster = ShowNtscGuide ? PreviewRaster.Ntsc486Reference : null;
        externalPreview?.UpdateGeometry(aspect, frame is { NoInput: false } && SpeakerPreferences.ShowSafeArea,
            ShowNtscGuide && SpeakerPreferences.ShowNtsc480Guide, raster);
        var guides = PreviewGeometry.MeasureGuides(bounds.Width, bounds.Height, raster);
        PictureLayers.TopBand.Height = guides.CanDrawCrop ? guides.CropHeights.Top : 0;
        PictureLayers.BottomBand.Height = guides.CanDrawCrop ? guides.CropHeights.Bottom : 0;
        PictureLayers.Crop.Visibility = frame != null && guides.CanDrawCrop && SpeakerPreferences.ShowNtsc480Guide ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateClock()
    {
        if (presented && (session != null || camera?.IsCapturing == true) && !stopping && !closed)
            clock.Start();
        else
            clock.Stop();
    }

    private long nextMetricsUpdate;

    private void Paint(object? sender, object e)
    {
        if (presented && camera is { IsCapturing: true } input && cameraFeed != null)
        {
            PaintCamera(input, cameraFeed);
            return;
        }
        if (!presented || stopping || session is not { } active)
            return;
        var now = Environment.TickCount64;
        if (now >= nextMetricsUpdate)
        {
            string elapsed = ClipClock.Update(recording != null);
            if ((fullscreen || externalPreview != null) && recording != null) FullCommands.UpdateClockText(elapsed);
            if (displayedAudio != active.AudioInfo)
            {
                displayedAudio = active.AudioInfo;
                PictureHud.ShowAudio(displayedAudio, StudioLabels.Get, StudioLabels.Culture);
            }
            Metrics.Show(active.ReadMetrics(StudioLabels.Get, StudioLabels.Culture));
            nextMetricsUpdate = now + 250;
        }
        UpdateSpeakerStatus();
        if (canRecord != active.CanStartRecording)
            UpdateCommands();
        bool? previousNoInput = frame?.NoInput;
        if (active.TryTakeLatest(ref frame) && frame != null) PaintFrame(frame, previousNoInput);
        if (active.RenderScopes)
            active.VisitScopes(PaintScope);
        if (active.RenderSpectrum)
            PaintSpectrum(active.AudioSpectrum);
        if (InstrumentDeck.InstrumentsHost.Visibility == Visibility.Visible && EventRows.Visibility == Visibility.Visible)
            PaintEvents(active.ReadEvents());
        if (AudioPanel.Visibility == Visibility.Visible && active.AudioLevels is { } levels)
        {
            AudioPanel.UpdateLevels(levels, System.Globalization.CultureInfo.CurrentCulture);
            AudioPanel.StepBallistics();
        }
    }

    private (int Width, int Height, double Aspect, bool NoInput) lastPictureGeometry;

    private void PaintFrame(PreviewFrame frame, bool? previousNoInput)
    {
        if (PicturePanel.Visibility == Visibility.Visible || externalPreview != null)
            PaintPixels(Picture, frame.Pixels, frame.Width, frame.Height);
        externalPreview?.SetPreviewImage(Picture.Source, true);
        var geometry = (frame.Width, frame.Height, frame.DisplayAspectRatio, frame.NoInput);
        if (displayedPictures == 0 || externalPreview != null && geometry != lastPictureGeometry)
            FitPicture();
        lastPictureGeometry = geometry;
        PictureHud.Visibility = Visibility.Visible;
        PictureHud.Show(frame.NoInput, frame.SignalWidth, frame.SignalHeight, frame.SignalFormat ?? frame.Format.ToString(),
            frame.SignalScanMode, ++displayedPictures, StudioLabels.Get, StudioLabels.Culture, null);
        PictureLayers.Guides.Visibility = !frame.NoInput && SpeakerPreferences.ShowSafeArea ? Visibility.Visible : Visibility.Collapsed;
        inputState = StudioLabels.Get(frame.NoInput ? "NoInputSignal" : "SignalPresent");
        if (previousNoInput != frame.NoInput) RefreshScopeRange();
        if (previousNoInput != frame.NoInput && !WritingClip && !recordingTransition)
        {
            ShowClipStatus(inputState, StudioLabels.Get(frame.NoInput ? (camera is null ? "TestSignalSimulatedNoInput" : "NoInputSignal") : "ReceivingVideo"));
        }
        else if (previousNoInput != frame.NoInput)
            RefreshFooterSignal();
        Toolbar.StageSignalText.Text = StudioLabels.Get(frame.NoInput ? "VideoUnlocked" : "VideoLocked");
        Toolbar.StageSignalDot.Fill = global::CaptureRack.App.StudioBrushes.Resolve(this, frame.NoInput ? "StudioCautionBrush" : "StudioSignalLockBrush");
        Toolbar.StageSignalBadge.Background = global::CaptureRack.App.StudioBrushes.Resolve(this, frame.NoInput ? "StudioCautionSoftBrush" : "StudioSignalLockSoftBrush");
        ShowFilterError(frame.FilterError);
    }

    private void UpdateInstrumentHeader(SplitSecondaryInstrument panel, StereoLevels? levels = null)
    {
        levels ??= displayedSpectrum;
        var events = displayedEvents;
        InstrumentDeck.ShowCaption(InstrumentCaption.For(panel, levels, levels?.MonitorRoute ?? AudioMonitorRoute.Default,
            (events?.Events.Count ?? 0, events?.SignalLossCount ?? 0, events?.SignalLossDuration ?? TimeSpan.Zero),
            StudioLabels.Get, StudioLabels.Culture));
    }

    private void ClearSpectrum()
    {
        displayedSpectrum = null;
        PcmSpectrum.Clear();
        UpdateInstrumentHeader(Presentation.Arrange(requestedLayout, splitInstrument).PanelInstrument);
    }

    private void PaintSpectrum(StereoLevels? levels)
    {
        if (ReferenceEquals(displayedSpectrum, levels)) return;
        if (levels == null)
        {
            ClearSpectrum();
            return;
        }

        var previous = displayedSpectrum;
        bool routeChanged = previous != null && previous.MonitorRoute != levels.MonitorRoute;
        if (routeChanged || (previous?.Spectrum != null && levels.Spectrum == null))
            PcmSpectrum.Clear();
        if (previous?.SampleRate != levels.SampleRate || previous.SampleBits != levels.SampleBits ||
            previous.ChannelCount != levels.ChannelCount || routeChanged)
            UpdateInstrumentHeader(SplitSecondaryInstrument.Spectrum, levels);
        if (levels.Spectrum is { } bins)
        {
            if (previous?.Spectrum == null || previous.SampleRate != levels.SampleRate ||
                previous.SpectrumFloorDbfs != levels.SpectrumFloorDbfs || routeChanged)
                PcmSpectrum.SetScale(levels.SampleRate, levels.SpectrumFloorDbfs, StudioLabels.Culture);
            PcmSpectrum.Paint(bins, levels.SpectrumFloorDbfs);
        }
        displayedSpectrum = levels;
    }

    private void PaintEvents(TestSignalEvents status)
    {
        if (displayedEvents == status) return;
        var signal = StudioLabels.Get(status.NoInput switch { true => "NoInputSignal", false => "SignalPresent", _ => "WaitingFrames" });
        LockSummary.Text = string.Format(StudioLabels.Culture, StudioLabels.Get("StudioLockSummary"), signal, status.SignalLossCount,
            status.SignalLossDuration.TotalSeconds);
        FrameSummary.Text = string.Format(StudioLabels.Culture, StudioLabels.Get("StudioFrameSummary"), status.NoInputFrames,
            status.MissingFrames, status.PreviewSkippedFrames);
        if (!ReferenceEquals(displayedEvents?.Events, status.Events))
        {
            EventRows.Show(status.Events, StudioLabels.Get, StudioLabels.Culture);
        }
        displayedEvents = status;
        if (Presentation.Arrange(requestedLayout, splitInstrument).PanelInstrument == SplitSecondaryInstrument.Events)
            UpdateInstrumentHeader(SplitSecondaryInstrument.Events);
    }

    private void ShowFilterError(string? error)
    {
        if (filterError == error)
            return;
        filterError = error;
        FilterWarning.Text = error is null ? "" : string.Format(StudioLabels.Culture, StudioLabels.Get("StudioFilterError"), error);
        FilterWarning.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal static void PaintPixels(Image target, byte[] pixels, int width, int height) =>
        CaptureRack.Studio.StudioInstrumentDeck.PaintPixels(target, pixels, width, height);

    internal void Close()
    {
        closed = true;
        if (camera != null) camera.StateChanged -= CameraChanged;
        (camera as IDisposable)?.Dispose();
        spaceTimer.Stop();
        space.Clear();
        clock.Stop();
        clock.Tick -= Paint;
        // Window.Closed has no deferral. The producer uses a dedicated worker and never waits on this dispatcher.
        var completion = session?.StopAsync();
        CloseSpeaker();
        try { completion?.GetAwaiter().GetResult(); }
        catch (Exception ex) { Debug.WriteLine(ex); }
        session = null;
        SaveSpeakerPreferences();
        preferenceWrite.GetAwaiter().GetResult();
        ClearPreview();
    }
}
