using System.Globalization;
using CaptureRack.Audio;
using CaptureRack.Core;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Globalization.NumberFormatting;
using Windows.Storage;

namespace CaptureRack.Uno;

public sealed partial class RfFileWorkspace : UserControl
{
    private global::CaptureRack.App.Controls.BroadcastMeterControl AudioMeter => CapturePage.StereoMeter;
    private Studio.StudioWorkspaceStage StageGrid => CapturePage.StageGrid;
    private Studio.StudioCaptureWorkbench Workbench => CapturePage.Workbench;
    private Studio.StudioTransportFooter TransportFooter => CapturePage.CaptureFooter;
    private Studio.StudioFooterGrid FooterLayout => CapturePage.FooterLayout;
    private Studio.StudioCaptureCommands ReceiverCommands => CapturePage.CaptureCommands;
    private Studio.StudioRecordingClock ClipClock => CapturePage.RecordingClock;
    private Studio.StudioTelemetryStrip Metrics => CapturePage.Metrics;
    private Studio.StudioStatusFooter StatusFooter => CapturePage.StatusFooter;
    private Studio.StudioRfMeasurements RfMeasurements => CapturePage.RfMeasurements;
    private StackPanel MeterSummary => CapturePage.FooterTelemetry;

    private Studio.StudioRfPlaybackBar FileTransport => StageGrid.RfPlaybackBar;
    private Studio.StudioStageToolbar Toolbar => StageGrid.Toolbar;
    private Studio.StudioMonitorStage MonitorViewport => StageGrid.Viewport;
    private Studio.StudioInstrumentDeck InstrumentDeck => StageGrid.Deck;

    private Studio.StudioRfSelectors Selectors => DecoderToolbar.Selectors;
    private Studio.StudioRfDecoderMenu DecoderMenu => DecoderToolbar.DecoderMenu;
    private Studio.StudioRfSourceCard SourceCard => RfPanel.SourceCard;
    private Studio.StudioRfTuning Tuning => RfPanel.CaptureTuningCard;
    private Studio.StudioRfTelemetry Telemetry => RfPanel.Telemetry;
    private TextBlock TuningWarning => RfPanel.TuningWarning;
    private TextBlock ClipStatus => RfPanel.ClipStatus;
    private StackPanel ReceiverControls => RfPanel.ReceiverNotices;
    private Button PlayButton => FileTransport.RfPlayPauseButton;
    private Button PreviousField => FileTransport.RfStepBack;
    private Button NextField => FileTransport.RfStepForward;
    private Button WholeFrame => FileTransport.RfFieldHoldButton;
    private Studio.StudioRfTimeline Timeline => FileTransport.Timeline;
    private TextBlock Time => FileTransport.RfPlaybackTime;
    private readonly ToolTip SampleNumbers = new();

    private Studio.StudioRfScopeCard DecodedScope => InstrumentDeck.RfStage;
    private Studio.StudioRfWaveform Waveform => DecodedScope.RfScopeViewbox;
    private global::CaptureRack.App.Controls.RfSpectrumPlot SpectrumPlot => InstrumentDeck.SpectrumBody.InstrumentFft;
    private ComboBox SignalPlane => DecodedScope.RfScopeSource;
    private RfScopeSignal ScopeSignal => (RfScopeSignal)SignalPlane.SelectedIndex;
    private TextBlock ScopeReading => DecodedScope.RfScopeValue;
    private TextBlock ScopeScaleHigh => DecodedScope.RfScaleHigh;
    private Microsoft.UI.Xaml.Shapes.Polyline DecodedTrace => DecodedScope.RfScopeViewbox.First;
    private bool pcmSpectrum;

    private Slider Progress => Timeline.Seek;

    private Button OpenButton => FilePicker.Open;
    private TextBlock PlaybackPath => FilePicker.PathLabel;

    private Microsoft.UI.Xaml.Shapes.Polyline TraceA => Waveform.First;
    private Microsoft.UI.Xaml.Shapes.Polyline TraceB => Waveform.Second;

    private Image DecodedPicture => PictureLayers.Picture;

    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1d / 60) };
    private readonly DispatcherTimer seekDebounce = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private readonly CancellationTokenSource lifetime = new();
    private RfFileMonitorSession? session;
    private RfPlaybackFile? file;
    private RfMeasurement? displayedWaveform;
    private RfFileMonitorSnapshot? displayedState;
    private long? displayedPosition;
    private long displayedEpoch = -1;
    private long nextTextUpdate;
    private long nextWaveformUpdate;
    private long? pendingSeek;
    private bool seeking;
    private bool dragging;
    private bool updating;
    private bool working;
    private bool presented;
    private bool PictureVisible => presented && (Workbench.Visibility == Visibility.Visible || externalPreview != null);
    private bool closed;
    private string? fileError;
    private string? openingPath;

    internal event Action<double>? SplitRatioCommitted;
    internal void ApplyDecoderLanguage()
    {
        SpectrumPlot.IdleText = StudioLabels.Get("ScopeWaiting");
        InstrumentDeck.SplitRightSwitcher.ApplyLanguage(StudioLabels.Get);
        InstrumentDeck.VectorBody.VectorAxes.Text = StudioLabels.Get("VectorAxes");
        InstrumentDeck.LumaCard.ApplyLanguage(StudioLabels.Get);
        RefreshVideoScopeAxis();
        FileTransport.ApplyLanguage(StudioLabels.Get);
        DecoderToolbar.Bind(StudioLabels.Get);
        BindTuningChoices();
        CaptureRack.Studio.StudioRfScopeChoices.ApplyLanguage(SignalPlane, StudioLabels.Get);
        BindDecoders();
        AudioMeter.ApplyLanguage(StudioLabels.Get, StudioLabels.Culture);
        RfMeterRack.ApplyLanguage(StudioLabels.Get, StudioLabels.Culture);
    }

    private int SelectedFieldMode => Math.Max(0, DecoderToolbar.FieldMode);
    private ComboBox Raster => DecoderMenu.RegionPart;

    internal event Action? ReceiverKindChanged;
    private ComboBox SourceKind => SourceCard.DeviceBox;
    private Studio.StudioRfFilePicker FilePicker => SourceCard.FilePicker;
    private Button RefreshReceivers => SourceCard.RefreshButton;
    private NumberBox SampleRate => SourceCard.FileRate;
    private RfDeviceChoice? SelectedDevice => SourceKind.SelectedItem as RfDeviceChoice;
    internal int ReceiverKind => SelectedDevice?.Ddd != null ? 2 : SelectedDevice?.Rtl != null ? 1 : 0;
    private bool scanned;
    private bool bindingCatalog;
    private List<Func<string>> discoveryMessages = [];

    private ComboBox DddRate => Tuning.DddRate;
    private ComboBox DddFormat => Tuning.Format;
    private ComboBox DddSwitches => Tuning.Sw401;
    private CheckBox DddRamp => Tuning.TestRamp;
    private ComboBox FrequencyPreset => Tuning.FrequencyPreset;
    private ComboBox RatePreset => Tuning.RatePreset;
    private ComboBox RtlMode => Tuning.RtlMode;
    private ComboBox HifiFormat => Tuning.Format;
    private NumberBox FrequencyHz => Tuning.Frequency;
    private NumberBox InputRate => Tuning.CustomRate;
    private global::CaptureRack.Studio.StudioVgaControl VgaControl => Tuning.VgaControl;
    private Slider Vga => VgaControl.Slider;
    private TextBox IqFolder => ReceiverOutput.OutputPath;
    private Button BrowseIq => ReceiverOutput.BrowseButton;
    internal Studio.StudioStatusFooter Footer => StatusFooter;
    private TextBlock State => StatusFooter.StatusTitleText;
    private TextBlock CapacityStatus => ReceiverOutput.InspectorStorageStatus;

    internal Studio.StudioCaptureWorkbench CaptureWorkbench => Workbench;

    private readonly ComboBoxItem SwitchPlane;

    private Studio.StudioPreviewHud PictureHud => MonitorViewport.MonitorPicture.PreviewHudPill;
    private Studio.StudioPreviewPlaceholder IdlePreview => MonitorViewport.MonitorPicture.PreviewPlaceholder;
    private Studio.StudioPreviewPicture PictureLayers => MonitorViewport.MonitorPicture.PictureLayers;
    private Button FullScreenButton => MonitorViewport.MonitorPicture.PreviewFullscreenButton;
    private Border PictureCanvas => MonitorViewport.MonitorPicture.Housing;
    private Border PictureBounds => MonitorViewport.MonitorPicture.PreviewSurface;

    internal Studio.StudioOutputCard OutputSettingsCard => ReceiverOutput;
    internal Studio.StudioFullscreenCommands FullscreenControls => FullCommands;
    private global::CaptureRack.App.Views.FullscreenPreviewWindow? externalPreview;
    private Studio.StudioFullscreenCommands FullCommands => externalPreview?.Transport ?? FullscreenBar.Commands;

    internal void SetExternalPreview(global::CaptureRack.App.Views.FullscreenPreviewWindow? window)
    {
        externalPreview = window;
        if (window != null && decodedFrame is { } frame)
            MonitorWorkspace.PaintPixels(DecodedPicture, frame.Pixels, frame.Width, frame.Height);
        FitDecodedPicture();
        UpdatePlaceholder();
        UpdateFullscreenControls();
    }

    public RfFileWorkspace()
    {
        InitializeComponent();
        CapturePage.ArrangeMeter(rf: true);
        RfMeasurements.Visibility = Visibility.Visible;
        ReceiverCommands.Visibility = Visibility.Collapsed;
        PlayButton.Click += Play_Click;
        PreviousField.Click += Step_Click;
        NextField.Click += Step_Click;
        WholeFrame.Click += WholeFrame_Click;
        SampleNumbers.Opened += SampleNumbers_Opened;
        ToolTipService.SetToolTip(Time, SampleNumbers);
        MonitorViewport.MonitorPicture.FullscreenRequested += () => ToggleFullscreen?.Invoke();

        FullscreenBar.Attach(this);
        MonitorViewport.RatioCommitted += value => SplitRatioCommitted?.Invoke(value);
        InstrumentDeck.SplitRightSwitcher.SplitEventsBtn.Visibility = Visibility.Collapsed;
        InstrumentDeck.SplitRightSwitcher.Selected += choice =>
        {
            splitInstrument = choice;
            UpdateInstrument();
        };
        foreach (var button in new[] { InstrumentDeck.LumaCard.ScopeLumaBtn, InstrumentDeck.LumaCard.ScopeParadeBtn,
            InstrumentDeck.LumaCard.ScopeScaleCodeBtn, InstrumentDeck.LumaCard.ScopeScaleIreBtn })
            button.Click += ChangeScopeOption;
        SpectrumPlot.IdleText = StudioLabels.Get("ScopeWaiting");
        SwitchPlane = CaptureRack.Studio.StudioRfScopeChoices.Populate(SignalPlane, StudioLabels.Get);
        InstrumentDeck.RfSpectrumRfBtn.Click += SpectrumSourceChanged;
        InstrumentDeck.RfSpectrumPcmBtn.Click += SpectrumSourceChanged;
        RfMeasurements.RfMeasureFlyout.Opened += (_, _) => UpdateMeasurementDetails();
        ShowRfMetrics(null);
        FullCommands.AudioMuteButton.Click += (_, _) => ToggleSpeaker?.Invoke();
        FullCommands.ExitButton.Click += (_, _) => ToggleFullscreen?.Invoke();
        FullCommands.RecordButton.Click += RecordIq_Click;
        FullCommands.PlaybackButton.Click += Play_Click;
        FullCommands.StepBackButton.Click += (_, e) => Step_Click(PreviousField, e);
        FullCommands.StepForwardButton.Click += (_, e) => Step_Click(NextField, e);
        ShowRfStatus(StudioLabels.Get("Idle"), StudioLabels.Get("RfReadyHint"));
        FooterLayout.SizeChanged += (_, args) => FooterLayout.ArrangeTelemetry(MeterSummary,
            StudioShellLayout.Footer(args.NewSize.Width, true).Compact);
        Loaded += (_, _) => RefreshMeterTheme();
        ActualThemeChanged += (_, _) => RefreshMeterTheme();
        SourceKind.ItemsSource = new[] { new RfDeviceChoice("rf:playback", StudioLabels.Get("RfPlayback"), null, null, false, true) };
        SourceKind.SelectedIndex = 0;
        RfPanel.ShowSource(new(RfSourceKind.File, false));
        SourceCard.RefreshButton.Click += RefreshReceivers_Click;
        SourceCard.CopyDiagnosticsButton.Click += (_, _) =>
        {
            var data = new DataPackage();
            data.SetText(string.Join(Environment.NewLine, new[] { SelectedDevice?.Label, SourceCard.Diagnostics.Text, Telemetry.Reading }
                .Where(value => !string.IsNullOrWhiteSpace(value))));
            Clipboard.SetContent(data);
        };
        SampleRate.ValueChanged += SampleRate_Changed;
        SourceKind.SelectionChanged += (_, _) =>
        {
            if (bindingCatalog || SelectedDevice == null) return;
            RememberRfSettings(rfSettings with { DeviceKey = SelectedDevice.Key });
            ApplyReceiverSelection();
        };
        Vga.ValueChanged += Vga_Changed;
        BrowseIq.Click += BrowseIq_Click;
        IqFolder.TextChanged += IqFolder_Changed;
        ReceiverOutput.RecordingLabelBox.TextChanged += (_, _) => ShowCapacity();
        DddRamp.Checked += (_, _) => ShowCapacity();
        DddRamp.Unchecked += (_, _) => ShowCapacity();
        IdlePreview.PlaceholderStartButton.Click += (sender, args) =>
        {
            if (!receiverMode && file == null) Open_Click(sender, args);
            else if (receiverMode) ReceiverPreview_Click(sender, args);
            else Play_Click(sender, args);
        };
        Toolbar.LayoutSegmentTrack.LayoutEventsBtn.Visibility = Visibility.Collapsed;
        Toolbar.LayoutSegmentTrack.Selected += (sender, _) =>
        {
            if (sender is Button { Tag: string tag } && Enum.TryParse<WorkspaceLayoutMode>(tag, out var layout))
                SelectLayout(layout);
        };
        ReceiverCommands.StartButtonPart.Click += ReceiverPreview_Click;
        ReceiverCommands.RecordButtonPart.Click += RecordIq_Click;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(DecodedPicture, "Decoded RF picture");
        OpenButton.Click += Open_Click;
        PlaybackPath.Visibility = Visibility.Visible;
        PlaybackPath.Text = StudioLabels.Get("RfPlaybackDropHint");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PlaybackPath, "RF file path");
        Progress.IsEnabled = false;
        Progress.StepFrequency = 1;
        Progress.IsThumbToolTipEnabled = false;
        Progress.ValueChanged += Seek_Changed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Progress, "RF playback position");
        SampleRate.Minimum = RfPlaybackFile.MinimumRateMsps;
        SampleRate.Maximum = RfPlaybackFile.MaximumRateMsps;
        ((DecimalFormatter)SampleRate.NumberFormatter).FractionDigits = 6;
        FileTransport.ApplyLanguage(StudioLabels.Get);
        DecoderToolbar.Bind(StudioLabels.Get);
        DecoderToolbar.DecoderChanged += DecoderChanged;
        DecoderToolbar.DisplayChanged += RepaintHeld;
        BindDecoders();
        PictureCanvas.SizeChanged += (_, _) => FitDecodedPicture();
        SignalPlane.SelectionChanged += (_, _) =>
        {
            DecodedTrace.Points.Clear();
            DecodedScope.RfScopeViewbox.Second.Points.Clear();
            ScopeReading.Text = "";
            decoder?.MeasureSwitch = !receiverMode || ScopeSignal == RfScopeSignal.HeadSwitch;
            UpdateInstrument();
        };
        rfHistory.Changed += PresentClip;
        spaceClock.Tick += (_, _) => RefreshCapacity();
        foreach (var menu in new[] { RtlMode, FrequencyPreset, RatePreset, DddRate, DddSwitches })
            menu.SelectionChanged += (_, _) => SaveTuning();
        HifiFormat.SelectionChanged += (_, _) => SaveTuning(formatEdited: true);
        DddRamp.Checked += (_, _) => SaveTuning();
        DddRamp.Unchecked += (_, _) => SaveTuning();
        Vga.ValueChanged += (_, _) => SaveTuning();
        FrequencyHz.ValueChanged += (_, _) => SaveTuning();
        InputRate.ValueChanged += (_, _) => SaveTuning();
        DecoderToolbar.DecoderChanged += _ => SaveDecoder();
        DecoderToolbar.DisplayChanged += _ => SaveDecoder();
        foreach (var menu in new[] { RtlMode, HifiFormat, FrequencyPreset, RatePreset })
            menu.SelectionChanged += (_, _) => RtlTuningChanged();
        FrequencyHz.ValueChanged += (_, _) => RtlTuningChanged();
        InputRate.ValueChanged += (_, _) => RtlTuningChanged();
        DddRate.SelectionChanged += (_, _) => ShowCapacity();
        DddFormat.SelectionChanged += (_, _) => ShowCapacity();
        clock.Tick += Paint;
        seekDebounce.Tick += CommitSeek;
        Progress.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => dragging = true), true);
        Progress.AddHandler(PointerReleasedEvent, new PointerEventHandler(EndDrag), true);
        Progress.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(EndDrag), true);
        AudioMeter.ApplyLanguage(StudioLabels.Get, CultureInfo.CurrentCulture);
        RfMeterRack.ApplyLanguage(StudioLabels.Get, CultureInfo.CurrentCulture);
    }

    internal event Action? SourceAvailabilityChanged;
    internal bool SessionActive { get; private set; }
    internal bool CanCheckFile { get; private set; }
    private void SetSourceAvailability(WorkspaceCommands commands, bool active)
    {
        if (CanSwitchSource == commands.Idle && CanCheckFile == commands.CanCheckFile && SessionActive == active) return;
        CanCheckFile = commands.CanCheckFile;
        CanSwitchSource = commands.Idle;
        SessionActive = active;
        SourceAvailabilityChanged?.Invoke();
    }

    internal bool CanSwitchSource { get; private set; } = true;
    private WorkspaceQcState foregroundQc;
    internal void SetForegroundQc(WorkspaceQcState value)
    {
        if (foregroundQc == value) return;
        foregroundQc = value;
        UpdateCommands();
    }

    internal bool CanOpenFile => !receiverMode && !closed && !working && !stepping && !seeking && pendingSeek == null;

    internal void SetPresented(bool visible)
    {
        presented = visible;
        UpdateRecordingIndicators();
        if (visible && !scanned)
        {
            scanned = true;
            _ = RefreshReceiversAsync();
        }
        RefreshCapacity();
        session?.RenderSpectrum = !receiverMode && PictureVisible && InstrumentDeck.ShowsRfSpectrum;
        if (visible && (receiverMode ? receiver != null : session != null))
        {
            displayedState = null;
            nextTextUpdate = 0;
            clock.Start();
        }
        else
            clock.Stop();
    }

    private WorkspaceLayoutMode selectedLayout = WorkspaceLayoutMode.Focus;
    internal bool HasMonitorAudio => selectedMode is { Options.AudioTrack: not VHSDecode.Preview.PreviewAudioTrack.None };

    internal bool RunShortcut(StudioShortcut command)
    {
        var args = new RoutedEventArgs();
        switch (command)
        {
            case StudioShortcut.Preview when receiverMode && ReceiverCommands.StartButtonPart.IsEnabled:
                ReceiverPreview_Click(ReceiverCommands.StartButtonPart, args); break;
            case StudioShortcut.Record when receiverMode && ReceiverCommands.RecordButtonPart.IsEnabled:
                RecordIq_Click(ReceiverCommands.RecordButtonPart, args); break;
            case StudioShortcut.PlayPause or StudioShortcut.Preview when !receiverMode && PlayButton.IsEnabled:
                Play_Click(PlayButton, args); break;
            case StudioShortcut.OpenFile when CanOpenFile:
                Open_Click(OpenButton, args); break;
            case StudioShortcut.PreviousField when !receiverMode && PreviousField.IsEnabled:
                Step_Click(PreviousField, args); break;
            case StudioShortcut.NextField when !receiverMode && NextField.IsEnabled:
                Step_Click(NextField, args); break;
            default: return false;
        }
        return true;
    }

    internal void SelectLayout(WorkspaceLayoutMode layout)
    {
        selectedLayout = layout;
        UpdateInstrument();
    }

    private void RefreshMeterTheme()
    {
        RfMeterRack.RefreshTheme();
        AudioMeter.RefreshTheme();
    }

    internal void ApplyLayoutLanguage()
    {
        MonitorViewport.Localize(StudioLabels.Get("SplitResizeTooltip"));
        Tuning.ApplyLanguage(StudioLabels.Get);
        Telemetry.ApplyLanguage(StudioLabels.Get);
        SourceCard.SourceSectionHeading.Text = StudioLabels.Get("RfSourceHeading");
        SourceCard.DeviceLabelText.Text = StudioLabels.Get("Device");
        SourceCard.RefreshLabel.Text = StudioLabels.Get("Refresh");
        SourceCard.FileRateLabel.Text = $"{StudioLabels.Get("RfMetricSampleRate")} (MSPS)";
        FilePicker.Label.Text = StudioLabels.Get("RfOpenFile");
        if (file == null) PlaybackPath.Text = StudioLabels.Get("RfPlaybackDropHint");
        UpdateCatalogLanguage();
        ReceiverOutput.OutputHeading.Text = StudioLabels.Get("Output");
        ReceiverOutput.BrowseLabel.Text = StudioLabels.Get("Browse");
        ReceiverOutput.RecordingLabelHeading.Text = StudioLabels.Get("RecordingLabelHeading");
        ReceiverOutput.RecordingLabelBox.PlaceholderText = StudioLabels.Get("RecordingLabelPlaceholder");
        ReceiverOutput.OutputHelpText.Text = StudioLabels.Get("OutputHelp");
        Toolbar.LayoutSegmentTrack.ApplyLanguage(StudioLabels.Get);
        if (!receiverMode) ShowPlaybackStatus(session?.Snapshot);
        ShowRfMetrics(latestMetrics, observe: false);
        UpdatePlaceholder();
    }

    private void UpdatePlaceholder()
    {
        bool needsFile = !receiverMode && file == null;
        bool noVideo = !HasDecodedVideo;
        bool hasPicture = decodedFrame != null && !noVideo;
        bool active = receiverMode ? receiver != null : session?.Snapshot.IsPlaying == true;
        bool canStart = needsFile ? CanOpenFile : receiverMode ? ReceiverCommands.StartButtonPart.IsEnabled : PlayButton.IsEnabled;
        var state = PreviewPlaceholderState.Resolve(receiverMode ? WorkspaceInputKind.RfReceiver : WorkspaceInputKind.RfFile,
            hasPicture, active, !noVideo, canStart, needsFile);
        IdlePreview.Present(state, StudioLabels.Get, StudioLabels.Culture.Name);
        PictureHud.Visibility = hasPicture ? Visibility.Visible : Visibility.Collapsed;
        externalPreview?.SetPreviewImage(hasPicture ? DecodedPicture.Source : null, hasPicture);
        externalPreview?.UpdatePlaceholder(IdlePreview);
        DecoderStatus.Visibility = fullscreen || noVideo ? Visibility.Collapsed : Visibility.Visible;
    }

    private WorkspaceLayoutMode DisplayedLayout => fullscreen ? WorkspaceLayoutMode.Focus : selectedLayout;
    internal double PreferredSplitRatio { get; set; } = 0.63;
    private bool HasDecodedVideo => selectedMode is { Options.AudioTrack: not VHSDecode.Preview.PreviewAudioTrack.VhsHiFi };
    private bool HasDecodedAudio => selectedMode is { Options.AudioTrack: not VHSDecode.Preview.PreviewAudioTrack.None };
    internal global::CaptureRack.App.WorkspaceCapabilities ShortcutCapabilities =>
        global::CaptureRack.App.WorkspaceCapabilities.Rf.WithRfMode(DecoderToolbar.PreviewType, DecoderToolbar.LdAudioIndex);
    private WorkspacePresentation RfPresentation => new(global::CaptureRack.App.WorkspaceCapabilities.Rf.WithDecodedTracks(
        HasDecodedVideo, HasDecodedAudio), true, false);
    private WorkspaceLayout instrumentLayout;
    private SplitSecondaryInstrument splitInstrument = SplitSecondaryInstrument.Vector;
    private bool SpectrumPanel => instrumentLayout.ShowsInstruments && instrumentLayout.PanelInstrument == SplitSecondaryInstrument.Spectrum;
    private bool ShowPcm => SpectrumPanel && HasDecodedAudio && pcmSpectrum;
    private bool ShowWaveform => instrumentLayout.ShowsRfOscilloscope && ScopeSignal == RfScopeSignal.Input;

    private void ShowInputChannels(bool iq)
    {
        DecodedScope.RfLegendALabel.Text = iq ? "I" : "ADC";
        DecodedScope.RfLegendBPanel.Visibility = iq ? Visibility.Visible : Visibility.Collapsed;
        RfMeterRack.IsIq = iq;
    }

    private void PaintInput(RfMeasurement measurement)
    {
        if (ScopeSignal == RfScopeSignal.Input) DecodedScope.RfScopeViewbox.Show(measurement);
    }

    private void SpectrumSourceChanged(object sender, RoutedEventArgs e)
    {
        pcmSpectrum = sender == InstrumentDeck.RfSpectrumPcmBtn;
        InstrumentDeck.SpectrumBody.Clear();
        UpdateInstrument();
    }

    private void UpdateInstrument()
    {
        if (CapturePage == null) return;
        UpdatePlaceholder();
        var layout = RfPresentation.Arrange(DisplayedLayout, splitInstrument);
        if (!instrumentLayout.ShowsPreview && layout.ShowsPreview && decodedFrame is { } frame)
            MonitorWorkspace.PaintPixels(DecodedPicture, frame.Pixels, frame.Width, frame.Height);
        bool showVideoScopes = layout.ShowsLuma &&
            (!instrumentLayout.ShowsLuma || instrumentLayout.PanelInstrument != layout.PanelInstrument);
        instrumentLayout = layout;
        if (!HasDecodedAudio) pcmSpectrum = false;
        StageGrid.ApplyLayout(layout, PreferredSplitRatio);
        InstrumentDeck.ShowCaption(InstrumentCaption.For(layout.PanelInstrument, null, default, default, StudioLabels.Get, StudioLabels.Culture));
        InstrumentDeck.RfSpectrumSwitcher.Visibility = SpectrumPanel && HasDecodedAudio ? Visibility.Visible : Visibility.Collapsed;
        Studio.StudioNavigation.ApplySegmentState(this, InstrumentDeck.RfSpectrumRfBtn, !ShowPcm);
        Studio.StudioNavigation.ApplySegmentState(this, InstrumentDeck.RfSpectrumPcmBtn, ShowPcm);
        SpectrumPlot.Visibility = ShowPcm ? Visibility.Collapsed : Visibility.Visible;
        bool iq = receiverMode ? !domesdayMode : file?.IsIq == true;
        DecodedScope.ShowSignal(ScopeSignal, iq, StudioLabels.Get);
        if (showVideoScopes)
        {
            videoScopes = null;
            RepaintHeld();
        }
        displayedWaveform = null;
        if (layout.ShowsRfOscilloscope) DrawSignalLine();
        UpdateAudioVisibility();
        RfMeterRack.Visibility = fullscreen ? Visibility.Collapsed : Visibility.Visible;
        RfMeterRack.IsIq = iq;
        session?.RenderSpectrum = !receiverMode && PictureVisible && InstrumentDeck.ShowsRfSpectrum;
        RefreshNow();
    }

    private async void Open_Click(object sender, RoutedEventArgs e) =>
        await OpenAsync(async () => (await DesktopFilePicker.PickAsync(RfPlaybackFile.Extensions))?.Path);

    internal Task OpenDroppedAsync(DataPackageView data) => OpenAsync(async () =>
    {
        var items = await data.GetStorageItemsAsync();
        return items.OfType<StorageFile>().FirstOrDefault(item =>
            RfPlaybackFile.Extensions.Contains(Path.GetExtension(item.Path), StringComparer.OrdinalIgnoreCase))?.Path
            ?? throw new InvalidDataException("Choose an RF FLAC, LDF, S16, RAW or CU8 file.");
    });

    private async Task OpenAsync(Func<Task<string?>> choose)
    {
        if (!CanOpenFile) return;
        working = true;
        UpdateCommands();
        try
        {
            string? path = await choose();
            if (closed || path == null) return;
            fileError = null;
            openingPath = path;
            ShowPlaybackStatus();
            var token = lifetime.Token;
            var source = await Task.Run(() =>
            {
                var probe = Path.GetExtension(path).ToLowerInvariant() is ".flac" or ".ldf"
                    ? FfmpegTools.FindTool("ffprobe") : null;
                return RfPlaybackFile.Open(path, probe, token);
            }, token);
            if (!closed) await SetFileAsync(source, 0);
        }
        catch (Exception ex) { fileError = ex.GetBaseException().Message; }
        finally
        {
            openingPath = null;
            working = false;
            if (!closed) RefreshNow();
        }
    }

    private async Task SetFileAsync(RfPlaybackFile source, long position)
    {
        var ffmpeg = source.ContainerRate == 0 ? null : FfmpegTools.FindTool("ffmpeg")
            ?? throw new IOException("FFmpeg is required to read RF FLAC files.");
        playGeneration++;
        inspections.Cancel();
        if (session != null) await session.DisposeAsync();
        if (closed) return;
        RetireDecoder();
        bool newlyOpened = file?.Path != source.Path;
        file = source;
        RfPanel.ShowSource(new(RfSourceKind.File, file != null));
        BindDecoders(selectHifiFile: newlyOpened);
        session = new RfFileMonitorSession(source, ffmpeg)
        {
            MinimumSpectrumInterval = RfFftAnalyzer.DisplayInterval,
            RenderSpectrum = PictureVisible && InstrumentDeck.ShowsRfSpectrum
        };
        displayedEpoch = -1;
        displayedPosition = null;
        PlaybackPath.Text = source.Path;
        Timeline.FileName.Text = System.IO.Path.GetFileName(source.Path);
        ToolTipService.SetToolTip(PlaybackPath, source.Path);
        ShowInputChannels(source.IsIq);
        updating = true;
        try
        {
            SampleRate.Value = source.RateMsps;
            Progress.Maximum = source.Samples;
            Progress.SmallChange = Math.Max(1, source.Rate / 100);
            Progress.LargeChange = source.Rate;
            Progress.Value = position;
        }
        finally { updating = false; }
        fileError = null;
        ResetInstruments();
        await session.SeekAsync(position);
        await InspectAsync();
    }

    private async void SampleRate_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (updating || working || seeking || session is not { } active || file is not { } source ||
            active.Snapshot.IsPlaying) return;
        var edited = source.WithRateMsps(args.NewValue);
        updating = true;
        try { sender.Value = edited.RateMsps; }
        finally { updating = false; }
        if (edited == source) return;
        working = true;
        UpdateCommands();
        try { await SetFileAsync(edited, active.Snapshot.Position); }
        catch (Exception ex) { fileError = ex.GetBaseException().Message; }
        finally
        {
            working = false;
            if (!closed) RefreshNow();
        }
    }

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        if (!PlayButton.IsEnabled || !CanOpenFile || session is not { } active) return;
        working = true;
        fileError = null;
        UpdateCommands();
        try
        {
            if (active.Snapshot.IsPlaying)
            {
                await PauseForInspectionAsync(active);
            }
            else StartPlayback(active);
        }
        catch (Exception ex) { fileError = ex.GetBaseException().Message; }
        finally
        {
            working = false;
            if (!closed) RefreshNow();
        }
    }

    private void Seek_Changed(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (updating || closed || working || file == null) return;
        inspections.Cancel();
        pendingSeek = Math.Clamp((long)Math.Round(args.NewValue), 0, file.Samples);
        ShowPosition(pendingSeek.Value);
        seekDebounce.Stop();
        if (dragging) seekDebounce.Start();
        else CommitSeek(null, EventArgs.Empty);
    }

    private void EndDrag(object sender, PointerRoutedEventArgs args)
    {
        dragging = false;
        CommitSeek(null, EventArgs.Empty);
    }

    private async void CommitSeek(object? sender, object e)
    {
        seekDebounce.Stop();
        if (closed || seeking || session is not { } active || pendingSeek == null) return;
        seeking = true;
        fileError = null;
        UpdateCommands();
        try
        {
            bool resume = active.Snapshot.IsPlaying;
            playGeneration++;
            RetireDecoder(clearPicture: !resume);
            await active.PauseAsync();
            // The old borrowed callback has returned. Use the latest slider position if
            // another seek arrived while its reader was closing.
            while (!closed && session == active && pendingSeek is { } position)
            {
                pendingSeek = null;
                if (resume && position < active.File.Samples)
                {
                    DecodedTrace.Points.Clear();
                    StartPlayback(active, position);
                    break;
                }
                if (resume) ClearInspection("");
                await active.SeekAsync(position);
                // An explicit playing seek to EOF has no destination frame. Only a paused
                // inspection should search backwards from its cursor for a nearby field.
                if (!resume && !closed && session == active && pendingSeek == null) await InspectAsync();
            }
        }
        catch (Exception ex) { fileError = ex.GetBaseException().Message; }
        finally
        {
            seeking = false;
            if (!closed) RefreshNow();
        }
    }

    internal event Action? SourceSignalChanged;
    internal string SourceDot => global::CaptureRack.App.RfMeterMetrics.SourceDot(
        !discovering && (receiverMode ? ReceiverReady : file != null),
        receiverMode ? receiver != null : session?.Snapshot.IsPlaying == true, recording != null, recentlyClipped);

    private void ShowStageBadge()
    {
        SourceSignalChanged?.Invoke();
        Toolbar.ShowSignal(global::CaptureRack.App.RfMeterMetrics.StageBadge(recording != null,
            receiverMode ? receiver != null : session?.Snapshot.IsPlaying == true, !receiverMode, file != null), StudioLabels.Get);
    }

    private void UpdateCommands()
    {
        if (receiverMode) { UpdateReceiverCommands(); return; }
        StatusFooter.SetRecordingState(false, false);
        CapturePage.ShowRecordingSweep(false, false);
        CapturePage.ShowRecordingTransition(null);
        ShowStageBadge();
        var state = session?.Snapshot;
        bool playing = state?.IsPlaying == true;
        var commands = new WorkspaceCommandState
        {
            Input = WorkspaceInputKind.RfFile,
            ForegroundQc = foregroundQc,
            SettingsReady = true,
            SourceReady = session != null,
            Loading = working || stepping || seeking || pendingSeek != null,
            Closing = closed,
            PreviewActive = playing,
            PreviewStop = PreviewStopState.Available
        }.Evaluate();
        SetSourceAvailability(commands, playing);
        var transport = new RfPlaybackControls(playing, file != null && state?.Position == file.Samples,
            !CanOpenFile, stepping, DecoderToolbar.IsTemporaryFieldHold, HasDecodedVideo && held != null, HasDecodedVideo && playing);
        OpenButton.IsEnabled = CanOpenFile;
        FileTransport.SetPlayback(playing, CanOpenFile && commands.PreviewOrPlayback.Enabled, StudioLabels.Get(transport.ActionLabel));
        FileTransport.SetInspection(transport, StudioLabels.Get(held?.Mode == 2 ? "RfFieldTop" : "RfFieldBottom"));
        WholeFrame.IsEnabled = transport.ShowHold;
        SampleRate.IsEnabled = commands.Idle && file != null;
        Progress.IsEnabled = !working && !stepping && !closed && file != null;
        SourceKind.IsEnabled = RefreshReceivers.IsEnabled = CanSwitchSource && !discovering;
        UpdateFullscreenControls();
        UpdatePlaceholder();
    }

    internal Action? ToggleSpeaker { get; set; }

    private void UpdateFullscreenControls()
    {
        if (!fullscreen && externalPreview == null) return;
        externalPreview?.SetRecordingTally(recording != null);
        bool playing = session?.Snapshot.IsPlaying == true;
        bool audioOn = SpeakerListening.ShowActiveIcon(settings.AudioMonitorEnabled, settings.AudioMonitorVolume);
        var transport = FullscreenTransport.ForSource(!receiverMode, file != null, HasDecodedVideo, recording != null);
        FullCommands.UpdateChrome(State.Text, StatusFooter.SignalBrushKey, recording != null, transitioning,
            receiverMode ? ClipClock.RecordingElapsed.Text : Time.Text, transport.ShowClock, receiverMode, ReceiverCommands.RecordButtonPart.IsEnabled,
            ReceiverCommands.RecordActionLabelPart.Text, ReceiverCommands.RecordButtonPart.Style, StudioLabels.Get("ExitPreviewFullScreen"),
            showAudioMute: HasMonitorAudio, audioMonitorActive: audioOn,
            audioMuteTooltip: StudioLabels.Get(audioOn ? "AudioMonitorOnTooltip" : "AudioMonitorOffTooltip"),
            showPlaybackButton: transport.ShowPlayback, playbackPlaying: playing, playbackEnabled: PlayButton.IsEnabled,
            playbackLabel: FileTransport.RfPlayPauseLabel.Text, showFieldStep: transport.ShowFieldStep,
            fieldStepEnabled: NextField.IsEnabled, stepBackTooltip: StudioLabels.Get("RfStepPrevTooltip"), stepForwardTooltip: StudioLabels.Get("RfStepNextTooltip"),
            switchDisplayTooltip: StudioLabels.Get("FullscreenDisplayTooltip"));
    }

    private void ShowPlaybackStatus(RfFileMonitorSnapshot? snapshot = null)
    {
        var status = RfPlaybackStatus.From(file, snapshot, openingPath, fileError);
        ShowRfStatus(StudioLabels.Get(status.TitleKey), status.Detail, status.Severity switch
        {
            global::CaptureRack.App.TelemetrySeverity.Danger => InfoBarSeverity.Error,
            global::CaptureRack.App.TelemetrySeverity.Normal => InfoBarSeverity.Success,
            _ => InfoBarSeverity.Informational
        });
    }

    private void ShowRfStatus(string title, string? detail = null, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        var bar = StatusFooter.SignalStatus;
        if (bar.Title == title && bar.Message == (detail ?? "") && bar.Severity == severity && State.Text == title) return;
        bar.Severity = severity;
        StatusFooter.SetDetails(title, detail ?? "");
        StatusFooter.ShowSignalSummary(false, false, detail ?? title, StudioLabels.Get);
        UpdateFullscreenControls();
    }

    private void RefreshNow()
    {
        UpdateCommands();
        if (receiverMode) return;
        if (session == null)
        {
            ShowPlaybackStatus();
            return;
        }
        if (presented)
        {
            nextTextUpdate = 0;
            displayedState = null;
            clock.Start();
            Paint(null, EventArgs.Empty);
        }
    }

    private void Paint(object? sender, object e)
    {
        if (closed || !presented) return;
        if (!PictureVisible)
        {
            // Keep transport and measurement readouts current without painting the hidden monitor.
            if (Environment.TickCount64 < nextTextUpdate) return;
            nextTextUpdate = Environment.TickCount64 + 150;
            if (receiverMode)
            {
                if (receiver?.TakeMeasurement() is { } footerReading) ShowRfMetrics(footerReading);
                UpdateReceiverCommands();
            }
            else if (session?.Snapshot is { } snapshot)
            {
                ShowRfMetrics(snapshot.Measurement);
                UpdateCommands();
                if (!snapshot.IsPlaying && !working && !seeking && pendingSeek == null) clock.Stop();
            }
            return;
        }
        PaintDecoded();
        if (receiverMode) { PaintReceiver(); return; }
        if (session is not { } active || file is not { } source) return;
        var state = active.Snapshot;
        if (displayedEpoch != state.Epoch)
        {
            ResetInstruments();
            displayedEpoch = state.Epoch;
            nextTextUpdate = 0;
        }
        if (active.TakeMeterReading() is { } reading)
        {
            RfMeterRack.Show(reading, applyTransforms: false);
        }
        RfMeterRack.StepBallistics();
        var (spectrum, spectrumPending) = active.ReadSpectrum();
        if (spectrum != null) InstrumentDeck.PaintRfSpectrum(spectrum);
        long now = Environment.TickCount64;
        if (ShowWaveform && state.Measurement is { } measurement &&
            !ReferenceEquals(measurement, displayedWaveform) && (!state.IsPlaying || now >= nextWaveformUpdate))
        {
            PaintInput(measurement);
            displayedWaveform = measurement;
            nextWaveformUpdate = now + 33;
        }
        if (state != displayedState && (!state.IsPlaying || now >= nextTextUpdate))
        {
            displayedState = state;
            nextTextUpdate = now + 100;
            UpdateCommands();
            if (!seeking && !dragging && pendingSeek == null) ShowPosition(state.Position);
            ShowPlaybackStatus(state);
            ShowRfMetrics(state.Measurement);
        }
        if (!state.IsPlaying && !working && !seeking && pendingSeek == null && !spectrumPending)
            clock.Stop();
    }

    private RfMeasurement? latestMetrics;
    private long? previousClipCount;
    private bool recentlyClipped;

    private void ShowRfMetrics(RfMeasurement? reading, bool observe = true)
    {
        latestMetrics = reading;
        RfMeasurements.RfMeasureLabel.Text = StudioLabels.Get("RfPeakSpan");
        RfMeasurements.RfPeakSpan.Text = reading == null ? "—" : reading.B is { } q
            ? $"{reading.A.Max - reading.A.Min} / {q.Max - q.Min}" : $"{reading.A.Max - reading.A.Min}";
        long? clips = reading == null ? null : reading.A.Clips + (reading.B?.Clips ?? 0);
        int? rate = receiverMode ? receiver?.SampleRate : file?.Rate;
        bool newClips = clips > (previousClipCount ?? 0);
        if (observe && recentlyClipped != newClips)
        {
            recentlyClipped = newClips;
            SourceSignalChanged?.Invoke();
        }
        var metrics = global::CaptureRack.App.RfMeterMetrics.Format(rate, clips, recentlyClipped,
            StudioLabels.Get, StudioLabels.Culture);
        if (observe) previousClipCount = clips;
        if (receiverMode && domesdayMode && SelectedDevice?.Ddd?.VendorId == 0x1209)
            metrics.Add(global::CaptureRack.App.RfFifoMetrics.DroppedSamples(reading?.Fifo?.ObservedDroppedSamples,
                reading?.FifoDisabled == true || reading?.Fifo?.CoverageLimited == true, StudioLabels.Get("RfFifoLost"), StudioLabels.Culture));
        if (decoder?.Locks is { } locks)
            metrics.Add(global::CaptureRack.App.RfMeterMetrics.DecoderLock(locks.HorizontalLocked, locks.VerticalLocked,
                locks.ColorLocked, locks.AudioLocked, StudioLabels.Get));
        Metrics.Show(metrics);
        if (RfMeasurements.RfMeasureFlyout.IsOpen) UpdateMeasurementDetails();
    }

    private void UpdateMeasurementDetails()
    {
        RfMeasurements.RfFile.Text = receiverMode ? recording?.Path ?? "" : file?.Path ?? "";
        RfMeasurements.SetDetails(latestMetrics, receiverMode ? !domesdayMode : file?.IsIq == true,
            receiverMode ? receiver?.SampleRate : file?.Rate, StudioLabels.Get, StudioLabels.Culture);
    }

    private void ShowPosition(long position)
    {
        if (file == null || position == displayedPosition) return;
        displayedPosition = position;
        updating = true;
        try { Progress.Value = position; }
        finally { updating = false; }
        Time.Text = $"{RfPlaybackFile.FormatPlaybackTime((double)position / file.Rate)} / " +
            RfPlaybackFile.FormatPlaybackTime((double)file.Samples / file.Rate);
        if (fullscreen || externalPreview != null) FullCommands.UpdateClockText(Time.Text);
        if (SampleNumbers.IsOpen) UpdateSampleNumbers();
    }

    private void SampleNumbers_Opened(object sender, RoutedEventArgs e) => UpdateSampleNumbers();

    private void UpdateSampleNumbers()
    {
        if (file != null) SampleNumbers.Content = $"{displayedPosition:N0} / {file.Samples:N0} samples";
    }

    private void ResetInstruments()
    {
        RfMeterRack.Reset();
        SpectrumPlot.Clear();
        DecodedScope.ScopeFft.Clear();
        if (ScopeSignal == RfScopeSignal.Input) DecodedScope.RfScopeViewbox.First.Points.Clear();
        DecodedScope.RfScopeViewbox.Second.Points.Clear();
        displayedWaveform = null;
        nextWaveformUpdate = 0;
        ShowRfMetrics(null);
    }

    internal void Close()
    {
        closed = true;
        spaceClock.Stop();
        folderSpace.Clear();
        lifetime.Cancel();
        CloseReceiver();
        clock.Stop();
        seekDebounce.Stop();
        pendingSeek = null;
        session?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        session = null;
        RetireDecoder();
        retiring.GetAwaiter().GetResult();
        lifetime.Dispose();
    }
}
