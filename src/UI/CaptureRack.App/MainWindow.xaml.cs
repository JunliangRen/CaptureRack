using CaptureRack.Monitoring.Video;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Audio;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.Storage;

namespace CaptureRack.App;

public sealed partial class MainWindow : Window
{
    private TextBlock PreviewDetail => PreviewHudPill.PreviewDetail;
    private TextBlock PreviewAudioDetail => PreviewHudPill.PreviewAudioDetail;
    private TextBlock PreviewTapeDetail => PreviewHudPill.PreviewTapeDetail;
    private TextBlock RecordingElapsed => RecordingClock.RecordingElapsed;
    private Grid RecordingReelRotor => RecordingClock.RecordingReelRotor;
    private ColumnDefinition TitleBarRightInset => TitleBarGrid.TitleBarRightInset;
    private Studio.StudioNavigation Navigation => TitleBarGrid.Navigation;
    private Button QuickSourceButton => TitleBarGrid.QuickSourceButton;
    private Microsoft.UI.Xaml.Shapes.Rectangle QuickSourceDot => TitleBarGrid.QuickSourceDot;
    private FontIcon QuickSourceIcon => TitleBarGrid.QuickSourceIcon;
    private TextBlock ConfigurationSummary => TitleBarGrid.ConfigurationSummary;
    private Flyout SourceRackFlyout => TitleBarGrid.SourceRackFlyout;
    private TextBlock SourceRackHeading => TitleBarGrid.SourceRackHeading;
    private TextBlock SourceRackLockNotice => TitleBarGrid.SourceRackLockNotice;
    private ItemsControl SourceRackList => TitleBarGrid.SourceRackList;
    private Border TitleBarDragRegion => TitleBarGrid.TitleBarDragRegion;
    private StackPanel TitleBarActions => TitleBarGrid.TitleBarActions;
    private Button ToggleInspectorButton => TitleBarGrid.ToggleInspectorButton;
    private Button OpenSettingsButton => TitleBarGrid.OpenSettingsButton;
    private Button LayoutFocusBtn => LayoutSegmentTrack.LayoutFocusBtn;
    private Button LayoutSplitBtn => LayoutSegmentTrack.LayoutSplitBtn;
    private Button LayoutScopesBtn => LayoutSegmentTrack.LayoutScopesBtn;
    private Button LayoutSpectrumBtn => LayoutSegmentTrack.LayoutSpectrumBtn;
    private Button LayoutEventsBtn => LayoutSegmentTrack.LayoutEventsBtn;
    private Studio.StudioLayoutStrip LayoutSegmentTrack => StageToolbar.LayoutSegmentTrack;
    private ContentPresenter RfOptionsSlot => StageToolbar.RfOptionsSlot;
    private ContentPresenter MonitorBarSlot => StageToolbar.MonitorBarSlot;
    private Border StageSignalBadge => StageToolbar.StageSignalBadge;
    private Microsoft.UI.Xaml.Shapes.Rectangle StageSignalDot => StageToolbar.StageSignalDot;
    private TextBlock StageSignalText => StageToolbar.StageSignalText;
    private TextBlock OutputHeading => OutputStorageCard.OutputHeading;
    private Button BrowseButton => OutputStorageCard.BrowseButton;
    private TextBlock BrowseLabel => OutputStorageCard.BrowseLabel;
    private TextBox OutputPath => OutputStorageCard.OutputPath;
    private StackPanel RecordingEncodingPanel => OutputStorageCard.RecordingEncodingPanel;
    private TextBlock RecordingOutputLabel => OutputStorageCard.RecordingOutputLabel;
    private Studio.StudioOutputPicker RecordingOutputPicker => OutputStorageCard.RecordingOutputPicker;
    private StackPanel VideoCodecPanel => OutputStorageCard.VideoCodecPanel;
    private TextBlock VideoCodecLabel => OutputStorageCard.VideoCodecLabel;
    private Studio.StudioVideoPicker VideoCodecPicker => OutputStorageCard.VideoCodecPicker;
    private StackPanel AudioCodecPanel => OutputStorageCard.AudioCodecPanel;
    private TextBlock AudioCodecLabel => OutputStorageCard.AudioCodecLabel;
    private Studio.StudioAudioPicker AudioCodecPicker => OutputStorageCard.AudioCodecPicker;
    private TextBlock AudioCodecFallbackHint => OutputStorageCard.AudioCodecFallbackHint;
    private StackPanel RecordingEncoderParameters => OutputStorageCard.RecordingEncoderParameters;
    private TextBlock RecordingBitrateLabel => OutputStorageCard.RecordingBitrateLabel;
    private TextBox RecordingBitrateBox => OutputStorageCard.RecordingBitrateBox;
    private Button BitratePresetAutoBtn => OutputStorageCard.BitratePresetAutoBtn;
    private Button BitratePreset15Btn => OutputStorageCard.BitratePreset15Btn;
    private Button BitratePreset25Btn => OutputStorageCard.BitratePreset25Btn;
    private Button BitratePreset50Btn => OutputStorageCard.BitratePreset50Btn;
    private Border RecordingBitrateErrorBanner => OutputStorageCard.RecordingBitrateErrorBanner;
    private TextBlock RecordingBitrateErrorText => OutputStorageCard.RecordingBitrateErrorText;
    private TextBlock RecordingLevelLabel => OutputStorageCard.RecordingLevelLabel;
    private TextBox RecordingLevelBox => OutputStorageCard.RecordingLevelBox;
    private CheckBox RecordingDeinterlaceBox => OutputStorageCard.RecordingDeinterlaceBox;
    private Border RecordingInterlacedBanner => OutputStorageCard.RecordingInterlacedBanner;
    private TextBlock RecordingInterlacedWarningText => OutputStorageCard.RecordingInterlacedWarningText;
    private Button EnableDeinterlaceQuickButton => OutputStorageCard.EnableDeinterlaceQuickButton;
    private TextBlock RecordingEncodingHint => OutputStorageCard.RecordingEncodingHint;
    private TextBlock RecordingLabelHeading => OutputStorageCard.RecordingLabelHeading;
    private TextBox RecordingLabelBox => OutputStorageCard.RecordingLabelBox;
    private TextBlock RecordingFilenamePreview => OutputStorageCard.RecordingFilenamePreview;
    private ProgressBar InspectorStorageBar => OutputStorageCard.InspectorStorageBar;
    private Button FooterStorageButton => FooterRightCluster.FooterStorageButton;
    private TextBlock StorageStatus => FooterRightCluster.StorageStatus;
    private ProgressBar FooterStorageBar => FooterRightCluster.FooterStorageBar;
    private Border FooterQcActivePill => FooterRightCluster.FooterQcActivePill;
    private ProgressRing FooterQcActiveSpinner => FooterRightCluster.FooterQcActiveSpinner;
    private TextBlock FooterQcStageText => FooterRightCluster.FooterQcStageText;
    private Button CancelQcButton => FooterRightCluster.CancelQcButton;
    private Button QcResultsButton => FooterRightCluster.QcResultsButton;
    private Microsoft.UI.Xaml.Shapes.Rectangle QcResultsDot => FooterRightCluster.QcResultsDot;
    private TextBlock QcResultsLabel => FooterRightCluster.QcResultsLabel;
    private Button StatusDetailsButton => FooterRightCluster.StatusDetailsButton;
    private Microsoft.UI.Xaml.Shapes.Rectangle StatusDot => FooterRightCluster.StatusDot;
    private TextBlock StatusTitleText => FooterRightCluster.StatusTitleText;
    private InfoBar SignalStatus => FooterRightCluster.SignalStatus;
    private TextBlock StatusFileName => FooterRightCluster.StatusFileName;
    private TextBlock LivePreviewStatus => FooterRightCluster.LivePreviewStatus;
    private TextBlock InspectorStorageStatus => OutputStorageCard.InspectorStorageStatus;
    private TextBlock OutputHelpText => OutputStorageCard.OutputHelpText;
    private FontIcon PreviewPlaceholderIcon => PreviewPlaceholder.PreviewPlaceholderIcon;
    private ProgressRing PreviewPlaceholderSpinner => PreviewPlaceholder.PreviewPlaceholderSpinner;
    private TextBlock PreviewPlaceholderText => PreviewPlaceholder.PreviewPlaceholderText;
    private TextBlock PreviewPlaceholderHint => PreviewPlaceholder.PreviewPlaceholderHint;
    private Button PlaceholderStartButton => PreviewPlaceholder.PlaceholderStartButton;
    private FontIcon PlaceholderStartIcon => PreviewPlaceholder.PlaceholderStartIcon;
    private TextBlock PlaceholderStartLabel => PreviewPlaceholder.PlaceholderStartLabel;
    private Image PreviewImage => PictureLayers.Picture;
    private Grid SafeAreaOverlay => PictureLayers.Guides;
    private Grid Ntsc480GuideOverlay => PictureLayers.Crop;
    private Border Ntsc480TopShade => PictureLayers.TopBand;
    private Border Ntsc480BottomShade => PictureLayers.BottomBand;

    private enum ActiveAppPage { Capture, QcCenter, Settings }

    private static readonly DeckLinkBackend DeckLink = new CaptureBackendRegistry(new DeckLinkBackend())
            .Get<DeckLinkBackend>(DeckLinkBackend.BackendId);
    private readonly WorkspaceModuleRegistry moduleRegistry = new();
    private ICaptureWorkspaceModule activeModule;
    private readonly Views.DeckLinkInspectorView deckLinkInspector = new();
    private readonly Controls.PreviewMonitorOptionsBar monitorOptionsBar = new();
    private readonly Views.PlannedBackendStageView plannedStageView = new();
    private readonly Views.DirectShowCapabilitiesView directShowCapabilitiesView = new();
    private readonly Views.FireWireCaptureView fireWireView = new();
    private readonly Views.TestSignalInspectorView testSignalInspector = new();
    private bool IsFireWireActive => activeModule.Descriptor.BackendId == CaptureRack.DirectShow.Windows.FireWire.MsTape.FireWireCapture.BackendId;
    private bool IsDirectShowActive => activeModule.Descriptor.BackendId == CaptureRack.DirectShow.Windows.Capture.DirectShowBackend.BackendId;
    private readonly Views.PlannedBackendInspectorView plannedInspectorView = new();
    private readonly QcSessionHistory qcHistory = new();
    private bool deckLinkScanned;
    private (string Device, string Driver, string Video, string Audio) recordingInput;
    private bool IsDeckLinkActive => activeModule.Descriptor.BackendId == DeckLinkBackend.BackendId;
    private bool IsTestSignalActive => activeModule.Descriptor.BackendId == TestSignal.BackendId;
    private bool HasLiveCapture => IsDeckLinkActive || IsTestSignalActive || LiveMediaSource is not null;
    private CapturePixelFormat RecordingVideoFormat => IsTestSignalActive ? TestSignal.PixelFormat : deckLinkInspector.SelectedVideoFormat;
    private CaptureAudioFormat RecordingAudioFormat => IsTestSignalActive ? TestSignal.AudioFormat : deckLinkInspector.SelectedAudioFormat;

    private CancellationTokenSource? captureStop;
    private CancellationTokenSource? qcStop;
    private Task<CaptureStats>? captureTask;
    private readonly DispatcherQueueTimer previewTimer;
    private readonly DispatcherQueueTimer detectedModeTimer;
    private bool checkingDetectedMode;
    private readonly Stopwatch recordingClock = new();
    private long displayedRecordingSeconds;
    private long displayedPreviewSkips;
    private long lastMissingFrames;
    private string? statusFilePath;
    private QcSessionHistoryEntry? latestQcEntry;
    private QcStage? activeQcStage;
    private PreviewFeed? preview;
    private PreviewFrame? previewFrame;
    private WriteableBitmap? previewBitmap;
    private Stream? bitmapPixels;
    private const double DefaultPreviewAspectRatio = 4d / 3;
    private double previewAspectRatio = DefaultPreviewAspectRatio;
    private double splitPreviewRatio = 0.63;
    private VideoMode? observedPreviewMode;
    private bool observedPreviewModeIsFallback;
    private (long? DeviceId, int? DeviceIndex, uint? Source, uint? Mode, CapturePixelFormat? Format) previewSelection;
    private double previewBoxWidth;
    private double previewBoxHeight;
    private bool loading;
    private bool closing;
    private bool closeAfterQc;
    private bool recordingSession;
    private bool recordingTransition;
    private bool restartPreviewRequested;
    private bool previewReady;
    private PreviewRecorder? previewRecorder;
    private DateTimeOffset recordingStarted;
    private bool pickingOutput;

    private ActiveAppPage activePage = ActiveAppPage.Capture;
    private ActiveAppPage pageBeforeSettings = ActiveAppPage.Capture;
    private WorkspaceLayoutMode workspaceLayout = WorkspaceLayoutMode.Split;
    private SplitSecondaryInstrument splitSecondary = SplitSecondaryInstrument.Vector;
    private Border InspectorPanel => WorkspacePage.InspectorPanel;
    private TextBlock InputHeading => WorkspacePage.InputHeading;
    private Button PinInspectorButton => WorkspacePage.PinInspectorButton;
    private FontIcon PinInspectorIcon => WorkspacePage.PinInspectorIcon;
    private Button CloseInspectorButton => WorkspacePage.CloseInspectorButton;
    private ScrollView InspectorScroller => WorkspacePage.InspectorScroller;
    private bool inspectorPinned = true;
    private bool inspectorOverlayOpen;
    private bool IsInspectorOpen => (StudioShellLayout.CanDockInspector(lastWindowWidth) && inspectorPinned) || inspectorOverlayOpen;
    private bool showSafeArea;
    private double lastWindowWidth = 1320;
    private double lastSweepTrackWidth;

    private Border StartButtonHost => CaptureCommands.StartButtonHostPart;
    private Button StartButton => CaptureCommands.StartButtonPart;
    private TextBlock PreviewActionLabel => CaptureCommands.PreviewActionLabelPart;
    private Border RecordButtonHost => CaptureCommands.RecordButtonHostPart;
    private Button RecordButton => CaptureCommands.RecordButtonPart;
    private TextBlock RecordActionLabel => CaptureCommands.RecordActionLabelPart;

    public MainWindow()
    {
        activeModule = moduleRegistry.DefaultModule;
        previewHoverTimer = DispatcherQueue.CreateTimer();
        previewHoverTimer.Interval = TimeSpan.FromMilliseconds(200);
        previewHoverTimer.IsRepeating = false;
        previewHoverTimer.Tick += (_, _) =>
        {
            previewHoverReady = true;
            UpdatePreviewFullscreenButton();
        };

        rfSeekDebounce = DispatcherQueue.CreateTimer();
        rfSeekDebounce.Interval = TimeSpan.FromMilliseconds(65);
        rfSeekDebounce.IsRepeating = false;
        rfSeekDebounce.Tick += (_, _) => CommitDebouncedRfSeek();

        InitializeComponent();
        Studio.StudioRfScopeChoices.Populate(RfScopeSource, false, L);
        SplitRightSwitcher.Selected += instrument => ApplySecondaryInstrument(splitSecondary = instrument);
        SpectrumBody.SpectrumPlot.SizeChanged += SpectrumPlot_SizeChanged;
        EventsToolbar.Bind(EventsBody);
        EventsToolbar.Copied += () => Controls.StudioFeedback.FlashCopied(EventsToolbar.CopyEventsIcon, "\uE8C8", themeRoot: RootShell);
        RfMeasureButton.RfMeasureFlyout.Opened += RfMeasureFlyout_Opened;
        LumaCard.ScopeLumaBtn.Click += ScopeWaveformMode_Click;
        LumaCard.ScopeParadeBtn.Click += ScopeWaveformMode_Click;
        LumaCard.ScopeScaleCodeBtn.Click += ScopeLumaScale_Click;
        LumaCard.ScopeScaleIreBtn.Click += ScopeLumaScale_Click;
        FooterRightCluster.OpenInspectorFromFooterRequested += OpenInspectorFromFooter_Click;
        FooterRightCluster.QcModeButtonRequested += QcModeButton_Click;
        FooterRightCluster.CancelQcButtonRequested += CancelQcButton_Click;
        FooterRightCluster.QcResultsButtonRequested += QcResultsButton_Click;
        StartButton.Click += StartButton_Click;
        RecordButton.Click += RecordButton_Click;
        RfSeek.ValueChanged += RfSeek_Changed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PreviewImage, "DeckLink video preview");
        OutputPath.IsTextPredictionEnabled = RecordingLabelBox.IsTextPredictionEnabled = false;
        PlaceholderStartButton.Click += PlaceholderStartButton_Click;
        BrowseButton.Click += BrowseButton_Click;
        OutputPath.TextChanged += OutputPath_TextChanged;
        RecordingOutputPicker.SelectionChanged += RecordingOutputChanged;
        VideoCodecPicker.SelectionChanged += RecordingOutputChanged;
        AudioCodecPicker.SelectionChanged += RecordingOutputChanged;
        RecordingBitrateBox.TextChanged += RecordingOutputChanged;
        BitratePresetAutoBtn.Click += DefaultBitrate_Click;
        BitratePreset15Btn.Click += BitratePreset_Click;
        BitratePreset25Btn.Click += BitratePreset_Click;
        BitratePreset50Btn.Click += BitratePreset_Click;
        RecordingLevelBox.TextChanged += RecordingOutputChanged;
        RecordingDeinterlaceBox.Checked += RecordingOutputChanged;
        RecordingDeinterlaceBox.Unchecked += RecordingOutputChanged;
        EnableDeinterlaceQuickButton.Click += EnableDeinterlaceQuick_Click;
        RecordingLabelBox.TextChanged += RecordingLabelBox_TextChanged;
        LayoutSegmentTrack.Selected += LayoutModeButton_Click;
        TitleBarGrid.SourceSelected += SelectSourceFromRack;
        SourceRackFlyout.Opening += SourceRackFlyout_Opening;
        ToggleInspectorButton.Click += ToggleInspectorButton_Click;
        OpenSettingsButton.Click += OpenSettings_Click;
        WorkspacePage.InspectorScrim.Tapped += InspectorScrim_Tapped;
        WorkspacePage.PinInspectorButton.Click += PinInspectorButton_Click;
        WorkspacePage.CloseInspectorButton.Click += CloseInspectorButton_Click;
        Navigation.Capture.Click += CaptureModeButton_Click;
        Navigation.QualityControl.Click += QcModeButton_Click;
        InitializeRfSeekInput();
        Activated += MainWindow_Activated;
        Closed += OnWindowClosed;
        rfInspector.OpenPlaybackRequested += OpenRfPlaybackFile;
        rfInspector.PlaybackFileDropped += path => _ = OpenRfPlaybackPathAsync(path);
        rfInspector.PlaybackFileDropFailed += msg => SetStatus("PreviewFailed", () => msg, InfoBarSeverity.Error);
        rfInspector.PreviewOptions.DisplayChanged += RefreshRfInspection;
        rfInspector.PreviewOptions.DecoderChanged += () =>
        {
            if (settingsReady && !closing && IsRfActive)
            {
                if (!rfSession.PreviewActive)
                {
                    DiscardRfInspection();
                    if (rfInspector.IsPlayback && rfInspector.PlaybackFile is { } file)
                        _ = InspectPausedRfWindowAsync(file);
                }
                UpdateNtsc480GuideLayout();
                SyncFullscreenPreviewWindow();
            }
            if (settingsReady && !closing && IsRfActive && !rfSession.PreviewActive && rfInspector.PreviewOptions.PreviewType == RfPreviewType.LaserDisc)
                ConfigureRfAudioMeter(newSession: true);
        };
        rfInspector.Changed += () =>
        {
            if (!IsRfActive || !settingsReady || closing) return;
            if (rfWasPlayback != rfInspector.IsPlayback)
            {
                rfWasPlayback = rfInspector.IsPlayback;
                ResetRfMonitor();
            }
#if REALTIME_RF
            if (heldOptions is not null && !rfSession.PreviewActive &&
                (!rfInspector.IsPlayback || heldOptions.InputSampleRateHz != rfInspector.PlaybackFile?.Rate))
                DiscardRfInspection();
#endif
            ConfigureRfAudioMeter();
            ApplyWorkspaceLayout();
            RenderCounts(null);
            UpdateRecordingFilenamePreview();
            UpdateControls();
        };
        rfInspector.SettingsPersistenceRequested += SettingsChanged;
        WireModularViews();
        ConfigureWindowChrome();
        InitializeSettings();
        InitializeSettingsInput();

        previewTimer = DispatcherQueue.CreateTimer();
        previewTimer.Interval = TimeSpan.FromMilliseconds(1000d / 60);
        var lastMonitorTick = 0L;
        previewTimer.Tick += (_, _) =>
        {
            if (IsFireWireActive && fireWireView.ActivePreview is { } active && !ReferenceEquals(preview, active))
            {
                ResetPreview(active);
                ResetMonitoring();
                ApplyPreviewSettingsToLiveFeed();
            }
            PresentPreview();
            var now = Stopwatch.GetTimestamp();
            if (UsesDoubleRatePreview && Stopwatch.GetElapsedTime(lastMonitorTick, now) < TimeSpan.FromMilliseconds(15))
                return;

            lastMonitorTick = now;
            UpdateDecodedMediaMonitoring();
            if (recordingClock.IsRunning)
                UpdateRecordingClock();
        };
        detectedModeTimer = DispatcherQueue.CreateTimer();
        detectedModeTimer.Interval = TimeSpan.FromSeconds(2);
        detectedModeTimer.Tick += async (_, _) => await RefreshDetectedPreviewModeAsync();

        ResizeWindowForDpi(1320, 840);
        AppWindow.Closing += OnClosing;
        ((FrameworkElement)Content).Loaded += OnLoaded;
    }

    private void WireModularViews()
    {
        directShowCapabilitiesView.StateChanged += DecodedMediaStateChanged;
        directShowCapabilitiesView.SettingsPersistenceRequested += (_, _) => SettingsChanged();
        fireWireView.StateChanged += DecodedMediaStateChanged;
        fireWireView.SettingsPersistenceRequested += (_, _) => SettingsChanged();
        testSignalInspector.ScenarioChanged += (_, _) =>
        {
            if (settingsReady && IsTestSignalActive)
            {
                UpdateRecordingFilenamePreview();
                UpdateConfigurationStatus();
                SettingsChanged();
            }
        };
        QcCenterPage.CheckFileRequested += async (_, _) => await PickAndCheckMediaFileAsync();
        QcCenterPage.RecoverMkvRequested += async (_, _) => await RecoverPartialMkvAsync();
        QcCenterPage.CancelQcRequested += (_, _) => CancelActiveQc();
        QcCenterPage.FileDropped += async (_, path) =>
        {
            if (qcStop is null && !closing && captureTask is null && !loading && !pickingOutput && !recordingTransition)
                await RunMediaQcFileAsync(path);
        };
        QcCenterPage.OpenArtifactRequested += async (_, tag) => await OpenQcArtifactAsync(tag);
        QcCenterPage.SaveTsReportRequested += async (_, report) => await SaveStreamReportAsync(QcJsonExport.From(report));
        QcCenterPage.SaveDvReportRequested += async (_, report) => await SaveStreamReportAsync(QcJsonExport.From(report));
        QcCenterPage.HistoryEntrySelected += (_, id) =>
        {
            if (qcHistory.Find(id) is { } entry)
                QcCenterPage.RenderEntry(entry);
        };
        QcCenterPage.ClearHistoryRequested += (_, _) =>
        {
            qcHistory.Clear();
            latestQcEntry = null;
            QcCenterPage.ClearDisplayedEntry();
            QcCenterPage.RenderHistory(qcHistory.Entries, null);
            RenderQcSummaryBadge();
            UpdateQcNavBadge();
            UpdateControls();
        };

        SettingsPage.BackRequested += (_, _) => TryBackFromSettings();
        SettingsPage.ThemeChanged += (_, theme) => OnThemeSelectionChanged(theme);
        SettingsPage.LanguageChanged += (_, language) => OnLanguageSelectionChanged(language);
        SettingsPage.DefaultLayoutChanged += (_, tag) =>
            SetWorkspaceLayout(tag == "Focus" ? WorkspaceLayoutMode.Focus : WorkspaceLayoutMode.Split, saveIfDefaultable: true);
        SettingsPage.PreviewDeinterlaceChanged += (_, tag) => SetPreviewDeinterlace(tag);
        SettingsPage.PreviewAspectChanged += (_, tag) => SetPreviewAspect(tag);
        SettingsPage.PreviewMatrixChanged += (_, tag) => SetPreviewMatrix(tag);
        rfSession.VerificationQueued += (qc, previous, result) =>
        {
            var display = RunRfQcAsync(qc, previous, result);
            rfQcTail = rfQcTail.IsCompleted ? display : Task.WhenAll(rfQcTail, display);
        };
        SettingsPage.AudioOutputsRequested += (_, _) => RefreshAudioOutputs();
        SettingsPage.AudioOutputChanged += (_, device) => SelectAudioOutputDevice(device);
        SettingsPage.RefreshToolsRequested += (_, _) => RefreshToolchainDiagnostics();
        SettingsPage.OpenSettingsFolderRequested += async (_, _) => await OpenSettingsFolderAsync();

        deckLinkInspector.RefreshDevicesRequested += async (_, _) => await RefreshDevicesAsync();
        deckLinkInspector.VancScanRequested += async (_, _) => await ScanVancAsync();
        deckLinkInspector.SelectionChanged += (_, _) =>
        {
            deckLinkInspector.ShowVancScanStatus("", scanning: false);
            UpdateControls();
            UpdateRecordingFilenamePreview();
            SettingsChanged();
            if (!loading && captureTask is null && IsDeckLinkActive)
                ShowInputSelectionStatus();
        };
        deckLinkInspector.VideoFormatChanged += (_, _) =>
        {
            deckLinkInspector.ShowVancScanStatus("", scanning: false);
            if (IsDeckLinkActive && captureStop is { IsCancellationRequested: false } stop)
            {
                restartPreviewRequested = true;
                SetStatus("StoppingPreview", "ReleasingInput");
                stop.Cancel();
            }
            UpdateRecordingFormat();
        };
        deckLinkInspector.AudioFormatChanged += (_, _) => UpdateRecordingFormat();
        deckLinkInspector.AudioChannelsChanged += (_, _) => UpdateRecordingFormat();
        deckLinkInspector.AnalogSettingsChanged += (_, _) => SettingsChanged();
        deckLinkInspector.VancSettingsChanged += (_, _) => SettingsChanged();

        monitorOptionsBar.DeinterlaceChanged += (_, tag) => SetPreviewDeinterlace(tag);
        monitorOptionsBar.AspectChanged += (_, tag) => SetPreviewAspect(tag);
        monitorOptionsBar.MatrixChanged += (_, tag) => SetPreviewMatrix(tag);
        monitorOptionsBar.SafeAreaChanged += (_, enabled) => SetSafeArea(enabled);
        monitorOptionsBar.Ntsc480GuideChanged += (_, enabled) => SetNtsc480Guide(enabled);
        monitorOptionsBar.AudioMonitorToggled += (_, _) => ToggleAudioMonitor();
        monitorOptionsBar.AudioMonitorVolumeChanged += (_, volume) => SetAudioMonitorVolume(volume);
        monitorOptionsBar.AudioMonitorRouteChanged += (_, route) => SetAudioMonitorRoute(route);
        monitorOptionsBar.AudioOutputsRequested += (_, _) => RefreshAudioOutputs();
        monitorOptionsBar.AudioOutputChanged += (_, device) => SelectAudioOutputDevice(device);
        StereoMeter.MonitorRouteSelected += (_, route) => SetAudioMonitorRoute(route);

        plannedStageView.SwitchToDeckLinkRequested += (_, _) =>
            SelectBackendModule(DeckLinkBackend.BackendId, persist: true);

        MountActiveModuleSlots();
    }

    private void ResizeWindowForDpi(int logicalWidth, int logicalHeight)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var dpi = GetDpiForWindow(hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var margin = (int)Math.Round(48 * scale);
        var width = Math.Min((int)Math.Round(logicalWidth * scale), Math.Max(800, workArea.Width - margin));
        var height = Math.Min((int)Math.Round(logicalHeight * scale), Math.Max(600, workArea.Height - margin));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    private void ConfigureWindowChrome()
    {
        RootShell.Background = ThemeBrush("StudioWindowBackgroundBrush");

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);
        Navigation.SizeChanged += (_, _) => UpdateSourceSummaryWidth();
        TitleBarActions.SizeChanged += (_, _) => UpdateSourceSummaryWidth();
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var bar = AppWindow.TitleBar;
            bar.PreferredHeightOption = TitleBarHeightOption.Standard;
            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        }
        UpdateTitleBarInsets();
    }

    private void UpdateTitleBarInsets()
    {
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var scale = RootShell.XamlRoot?.RasterizationScale ?? 1.0;
            var right = AppWindow.TitleBar.RightInset / scale;
            TitleBarRightInset.Width = new GridLength(Math.Max(136, right));
        }
        UpdateSourceSummaryWidth();
    }

    private void UpdateSourceSummaryWidth()
    {
        const double buttonChrome = 74, draggableSpace = 48, leftSpacing = 10;
        var reserved = TitleBarGrid.Padding.Left + Navigation.ActualWidth + leftSpacing + TitleBarActions.ActualWidth +
            TitleBarActions.Margin.Right + TitleBarRightInset.Width.Value + buttonChrome + draggableSpace;
        ConfigurationSummary.MaxWidth = Math.Clamp(lastWindowWidth - reserved, 0, 520);
    }

    private bool IsDarkTheme() => StudioBrushes.IsDark(RootShell);

    private void UpdateTitleBarTheme()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
            return;

        var dark = IsDarkTheme();
        var bar = AppWindow.TitleBar;
        bar.ButtonForegroundColor = dark ? Windows.UI.Color.FromArgb(255, 232, 236, 244) : Windows.UI.Color.FromArgb(255, 24, 29, 40);
        bar.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        bar.ButtonHoverBackgroundColor = dark ? Windows.UI.Color.FromArgb(28, 255, 255, 255) : Windows.UI.Color.FromArgb(20, 0, 0, 0);
        bar.ButtonPressedBackgroundColor = dark ? Windows.UI.Color.FromArgb(44, 255, 255, 255) : Windows.UI.Color.FromArgb(32, 0, 0, 0);
        bar.ButtonInactiveForegroundColor = dark ? Windows.UI.Color.FromArgb(160, 180, 190, 206) : Windows.UI.Color.FromArgb(160, 82, 93, 113);
        RootShell.Background = ThemeBrush("StudioWindowBackgroundBrush");
    }

    private Brush ThemeBrush(string key) => StudioBrushes.Resolve(RootShell, key);

    private void RefreshDynamicThemeBrushes()
    {
        UpdateTitleBarTheme();
        UpdateNavigationStyles();
        ApplyWorkspaceLayout();
        deckLinkInspector.RefreshTheme();
        directShowCapabilitiesView.RefreshTheme();
        fireWireView.RefreshTheme();
        rfInspector.RefreshTheme();
        RfMeterA.RefreshTheme();
        RfMeterB.RefreshTheme();
        ScopeFft.RefreshTheme();
        SpectrumBody.InstrumentFft.RefreshTheme();
        UpdateRfSpectrumSource();
        UpdateRecordingEncodingControls();
        monitorOptionsBar.RefreshTheme();
        RefreshMonitoringTheme();
        UpdateScopeModeButtons();
        UpdateInspectorLayout();
        ApplySafeAreaOverlay();
        RenderSourceRackList();
        RenderCaptureActions();
        RenderCounts(HasLiveCapture ? displayedStats : null);
        RenderCompactStatus();
        RenderQcSummaryBadge();
        UpdateQcNavBadge();
        UpdateConfigurationStatus();
        RefreshToolchainDiagnostics();
        StereoMeter.RefreshTheme();
        QcCenterPage.RefreshTheme();
        SplitResizeGrip.Background = ThemeBrush("StudioHairlineBrush");
        UpdateRecordingIndicator(recordingClock.IsRunning);
    }

    private void MountActiveModuleSlots()
    {
        InspectorSlot.Content = LiveMediaSource as UserControl ?? (IsDeckLinkActive ? deckLinkInspector :
            IsTestSignalActive ? testSignalInspector : IsRfActive ? rfInspector : plannedInspectorView);
        Grid.SetColumnSpan(StageToolbar, IsRfActive ? 2 : 1);
        Grid.SetRow(StereoMeter, IsRfActive ? 1 : 0);
        Grid.SetRowSpan(StereoMeter, IsRfActive ? 2 : 3);
        RfOptionsSlot.Content = IsRfActive ? rfInspector.PreviewOptions : null;
        MonitorBarSlot.Content = IsRfActive || HasLiveCapture ? monitorOptionsBar : null;
        MonitorBarSlot.Visibility = IsRfActive || HasLiveCapture ? Visibility.Visible : Visibility.Collapsed;
        MonitorViewport.Visibility = HasLiveCapture || IsRfActive ? Visibility.Visible : Visibility.Collapsed;
        StageSlot.Content = HasLiveCapture ? null : plannedStageView;
        RfStage.Visibility = IsRfActive ? Visibility.Visible : Visibility.Collapsed;
        StageSlot.Visibility = HasLiveCapture || IsRfActive ? Visibility.Collapsed : Visibility.Visible;

        if (IsDirectShowActive)
        {
            directShowCapabilitiesView.SetRecordingTarget(() => OutputPath.Text.Trim(), GetRecordingLabel,
                () => ReadRecordingEncoding(), () => ReadRecordingEncoding(validate: false));
            directShowCapabilitiesView.Bind(L);
            directShowCapabilitiesView.RefreshTheme();
        }
        else if (IsFireWireActive)
        {
            fireWireView.Bind(L, () => OutputPath.Text.Trim(), GetRecordingLabel);
            fireWireView.RefreshTheme();
        }
        else if (IsDeckLinkActive)
        {
            deckLinkInspector.RefreshTheme();
        }
        else if (IsRfActive)
        {
            ApplyRfLanguage();
        }
        else if (!HasLiveCapture)
        {
            plannedInspectorView.Bind(activeModule.Descriptor, L);
            plannedStageView.Bind(activeModule.Descriptor, L);
        }

        if (LiveMediaSource is null)
        {
            PreviewPlaceholderText.Text = L("WaitingPreview");
            PreviewPlaceholderHint.Text = L("PreviewBeforeRecording");
        }
        else
        {
            PreviewPlaceholderText.Text = L(LiveMediaSource.PreviewHint ?? "WaitingPreview");
            PreviewPlaceholderHint.Text = "";
        }
    }

    private void SelectBackendModule(string backendId, bool persist)
    {
        if (!CanSwitchWorkspaceSource)
            return;

        var target = moduleRegistry.Resolve(backendId);
        var changed = target.Descriptor.BackendId != activeModule.Descriptor.BackendId;
        activeModule = target;
        if (changed)
        {
            DiscardRfInspection();
            if (previewFullscreen)
                SetPreviewFullscreen(false);
            previewSelection = default;
            displayedStats = null;
            observedPreviewMode = null;
            observedPreviewModeIsFallback = false;
            appliedDecodedCapabilities = null;
            decodedInputReady = decodedFieldOrderAvailable = false;
            ResetPreview(null);
            UpdatePreviewAspectRatio(0, 0);
            ResetMonitoring();
        }

        MountActiveModuleSlots();
        ApplyModuleCapabilities();
        RenderSourceRackList();
        RenderCounts(HasLiveCapture ? displayedStats : null);
        UpdateControls();
        UpdateConfigurationStatus();

        if (changed && !loading && captureTask is null)
            ShowInputSelectionStatus();

        if (persist && changed)
            SettingsChanged();
        if (changed && IsDeckLinkActive && !deckLinkScanned)
            _ = RefreshDevicesAsync();
    }

    private void SourceRackFlyout_Opening(object? sender, object e) => RenderSourceRackList();

    private void SelectSourceFromRack(string backendId)
    {
        if (activePage != ActiveAppPage.Capture)
            NavigateToPage(ActiveAppPage.Capture);
        SelectBackendModule(backendId, persist: true);
    }

    private void SelectAudioOutputDevice(PlaybackDevice device)
    {
        PlaybackDevices.SelectedId = device.Id;
        audioOutputDeviceName = device.Id.Length == 0 ? "" : device.Name;
        RefreshAudioOutputs();
        SettingsChanged();
    }

    private void ApplyModuleCapabilities()
    {
        var presentation = ActivePresentation;
        var caps = presentation.Capabilities;
        StageToolbar.CanWrapOptions = true;
        LayoutSegmentTrack.Visibility = presentation.ShowsLayoutSelector ? Visibility.Visible : Visibility.Collapsed;
        StageSignalBadge.Visibility = HasLiveCapture || IsRfActive ? Visibility.Visible : Visibility.Collapsed;
        LayoutFocusBtn.Visibility = presentation.OffersLayout(WorkspaceLayoutMode.Focus) ? Visibility.Visible : Visibility.Collapsed;
        LayoutSplitBtn.Visibility = presentation.OffersLayout(WorkspaceLayoutMode.Split) ? Visibility.Visible : Visibility.Collapsed;
        LayoutScopesBtn.Visibility = presentation.OffersLayout(WorkspaceLayoutMode.Scopes) ? Visibility.Visible : Visibility.Collapsed;
        LayoutSpectrumBtn.Visibility = presentation.OffersLayout(WorkspaceLayoutMode.Spectrum) ? Visibility.Visible : Visibility.Collapsed;
        LayoutEventsBtn.Visibility = presentation.OffersLayout(WorkspaceLayoutMode.Events) ? Visibility.Visible : Visibility.Collapsed;
        monitorOptionsBar.ApplyCapabilities(caps, LiveMediaSource?.HasDeinterlace ?? true,
            matrix: !IsRfActive && LiveMediaSource is null, reserveRfControls: IsRfActive);
        UpdateNtsc480GuideLayout();
        SplitRightSwitcher.SplitSpectrumBtn.Visibility = presentation.OffersSplitSpectrum ? Visibility.Visible : Visibility.Collapsed;
        SplitRightSwitcher.SplitEventsBtn.Visibility = caps.SupportsEvents ? Visibility.Visible : Visibility.Collapsed;
        ApplyWorkspaceLayout();
        RfMeasureButton.Visibility = IsRfActive ? Visibility.Visible : Visibility.Collapsed;
        UpdateResponsiveFooter(lastWindowWidth);
        ConfigureRfAudioMeter();
        UpdateRecordingFilenamePreview();
    }

    private bool rackShowsRecording;
    private bool CapturingToFile => (rfSession.RecordingActive && !rfSession.RecordingStopping) && rfWriterActive ||
        recordingSession && !recordingTransition || LiveMediaSource is { IsRecording: true, IsFinalizing: false };

    private void RenderSourceRackList()
    {
        var canSwitch = CanSwitchWorkspaceSource;
        SourceRackLockNotice.Text = L("SourceRackLockedNotice");
        SourceRackLockNotice.Visibility = canSwitch ? Visibility.Collapsed : Visibility.Visible;

        rackShowsRecording = CapturingToFile;
        SourceRackList.ItemsSource = moduleRegistry.Modules.Select(module =>
        {
            var source = module.Descriptor;
            var selected = source.BackendId == activeModule.Descriptor.BackendId;
            bool writing = selected && rackShowsRecording;
            return new Studio.SourceRackRow(
                source.BackendId,
                source.IconGlyph,
                L(source.DisplayNameKey),
                L(source.SubtitleKey),
                L(writing ? "RecordingClock" : "SourceStatusPlanned"),
                writing || !source.IsImplementedInUi ? Visibility.Visible : Visibility.Collapsed,
                ThemeBrush(writing ? "StudioRecSoftBrush" : "StudioCardBrush"),
                ThemeBrush(writing ? "StudioRecTextBrush" : "StudioTextMutedBrush"),
                canSwitch,
                ThemeBrush(selected ? "StudioAccentSoftBrush" : "StudioPanelSecondaryBrush"),
                ThemeBrush(selected ? "StudioAccentBrush" : "StudioHairlineBrush"),
                ThemeBrush(selected ? "StudioAccentBrush" : "StudioTextSecondaryBrush"));
        }).ToArray();
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double previous = e.PreviousSize.Width;
        double width = lastWindowWidth = e.NewSize.Width;
        if (previous == width) return;

        UpdateTitleBarInsets();
        if (previous == 0 || StudioShellLayout.CanDockInspector(previous) != StudioShellLayout.CanDockInspector(width))
            UpdateInspectorLayout();
        if (previous == 0 || FooterLayoutFor(previous) != FooterLayoutFor(width))
            UpdateResponsiveFooter(width);
    }

    private (bool Compact, bool Narrow, bool Summary, bool AudioMeter) FooterLayoutFor(double width) =>
        StudioShellLayout.Footer(width, IsRfActive);

    private void UpdateResponsiveFooter(double width)
    {
        var (compact, narrow, summary, _) = FooterLayoutFor(width);
        FooterLayout.ArrangeTelemetry(FooterTelemetry, compact);
        FooterStorageButton.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        ConfigurationSummary.Visibility = summary ? Visibility.Visible : Visibility.Collapsed;
        UpdateAudioMeterVisibility(width);
    }

    private void UpdateInspectorLayout()
    {
        var canDock = StudioShellLayout.CanDockInspector(lastWindowWidth);
        bool dock = canDock && inspectorPinned;
        if (dock) inspectorOverlayOpen = false;
        WorkspacePage.ArrangeInspector(dock, inspectorOverlayOpen);
        UpdateInspectorButtonsVisuals(canDock);
        UpdateWheelFallbackState();
    }

    private void UpdateInspectorButtonsVisuals(bool canDock)
    {
        var open = InspectorPanel.Visibility == Visibility.Visible;
        PinInspectorButton.Visibility = canDock ? Visibility.Visible : Visibility.Collapsed;
        PinInspectorIcon.Glyph = inspectorPinned ? "\uE840" : "\uE718";
        ToggleInspectorButton.Background = open
            ? ThemeBrush("StudioSegmentActiveBrush")
            : StudioBrushes.Transparent;
    }

    private void ToggleInspector()
    {
        if (activePage != ActiveAppPage.Capture)
            NavigateToPage(ActiveAppPage.Capture);

        var canDock = StudioShellLayout.CanDockInspector(lastWindowWidth);
        (inspectorPinned, inspectorOverlayOpen) = StudioShellLayout.ChangeInspector(canDock, inspectorPinned, inspectorOverlayOpen, InspectorAction.Toggle);
        if (canDock) SettingsChanged();
        UpdateInspectorLayout();
    }

    private void OpenInspectorFromFooter_Click(object sender, RoutedEventArgs e)
    {
        if (activePage != ActiveAppPage.Capture)
            NavigateToPage(ActiveAppPage.Capture);

        if (!IsInspectorOpen)
            ToggleInspector();
    }

    private void ToggleInspectorButton_Click(object sender, RoutedEventArgs e) => ToggleInspector();

    private void PinInspectorButton_Click(object sender, RoutedEventArgs e)
    {
        (inspectorPinned, inspectorOverlayOpen) = StudioShellLayout.ChangeInspector(true, inspectorPinned, inspectorOverlayOpen, InspectorAction.Pin);
        SettingsChanged();
        UpdateInspectorLayout();
    }

    private void CloseInspectorButton_Click(object sender, RoutedEventArgs e)
    {
        (inspectorPinned, inspectorOverlayOpen) = StudioShellLayout.ChangeInspector(false, inspectorPinned, inspectorOverlayOpen, InspectorAction.Close);
        SettingsChanged();
        UpdateInspectorLayout();
    }

    private void InspectorScrim_Tapped(object sender, TappedRoutedEventArgs e)
    {
        inspectorOverlayOpen = false;
        UpdateInspectorLayout();
    }

    private void CaptureModeButton_Click(object sender, RoutedEventArgs e) => NavigateToPage(ActiveAppPage.Capture);

    private void QcModeButton_Click(object sender, RoutedEventArgs e) => NavigateToPage(ActiveAppPage.QcCenter);

    private void QcResultsButton_Click(object sender, RoutedEventArgs e) => NavigateToPage(ActiveAppPage.QcCenter);

    private void NavigateToPage(ActiveAppPage target)
    {
        if (activePage == target || IsCaptureRecording)
            return;

        if (target != ActiveAppPage.Capture && previewFullscreen)
            SetPreviewFullscreen(false);

        if (activePage == ActiveAppPage.Settings)
            SavePendingSettings();
        if (target == ActiveAppPage.Settings)
            pageBeforeSettings = activePage;

        activePage = target;
        WorkspacePage.Visibility = target == ActiveAppPage.Capture ? Visibility.Visible : Visibility.Collapsed;
        QcCenterPage.Visibility = target == ActiveAppPage.QcCenter ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = target == ActiveAppPage.Settings ? Visibility.Visible : Visibility.Collapsed;

        if (target == ActiveAppPage.Settings)
        {
            RefreshToolchainDiagnostics();
            RefreshAudioOutputs();
            SettingsPage.FocusBack();
        }
        else if (target == ActiveAppPage.Capture)
        {
            UpdateMonitorLayout();
        }

        UpdateRfFileSpectrum();
        UpdateNavigationStyles();
        UpdateCaptureFooter();
        UpdateWheelFallbackState();
    }

    private void UpdateNavigationStyles()
    {
        var locked = IsCaptureRecording;
        Navigation.QualityControl.IsEnabled = OpenSettingsButton.IsEnabled = !locked;
        ToolTipService.SetToolTip(Navigation.QualityControl, locked ? L("NavigationLockedRecording") : null);
        ToolTipService.SetToolTip(OpenSettingsButton, locked ? L("NavigationLockedRecording") : L("Settings"));
        Navigation.SetActive(activePage == ActiveAppPage.Capture, activePage == ActiveAppPage.QcCenter);
        var settingsBg = activePage == ActiveAppPage.Settings
            ? ThemeBrush("StudioSegmentActiveBrush")
            : StudioBrushes.Transparent;
        if (!ReferenceEquals(OpenSettingsButton.Background, settingsBg))
            OpenSettingsButton.Background = settingsBg;
    }

    private void ApplySegmentState(Button button, bool active) =>
        Studio.StudioNavigation.ApplySegmentState(RootShell, button, active);

    private void LayoutModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<WorkspaceLayoutMode>(tag, out var mode))
            SetWorkspaceLayout(mode, saveIfDefaultable: true);
    }

    private void SetWorkspaceLayout(WorkspaceLayoutMode mode, bool saveIfDefaultable)
    {
        workspaceLayout = mode;
        ApplyWorkspaceLayout();
        SyncSettingsPageSelections();
        if (saveIfDefaultable && mode is WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Focus)
            SettingsChanged();
    }

    private static void SetRowHeight(RowDefinition row, GridLength height)
    {
        if (row.Height != height)
            row.Height = height;
    }

    private static void SetColumnWidth(ColumnDefinition col, GridLength width)
    {
        if (col.Width != width)
            col.Width = width;
    }

    private void ApplyWorkspaceLayout()
    {
        var arrangement = ActivePresentation.Arrange(workspaceLayout, splitSecondary);
        var layout = arrangement.Mode;
        ApplySegmentState(LayoutFocusBtn, layout == WorkspaceLayoutMode.Focus);
        ApplySegmentState(LayoutSplitBtn, layout == WorkspaceLayoutMode.Split);
        ApplySegmentState(LayoutScopesBtn, layout == WorkspaceLayoutMode.Scopes);
        ApplySegmentState(LayoutSpectrumBtn, layout == WorkspaceLayoutMode.Spectrum);
        ApplySegmentState(LayoutEventsBtn, layout == WorkspaceLayoutMode.Events);

        RfMeterRack.Visibility = IsRfActive ? Visibility.Visible : Visibility.Collapsed;
        var showRfOscilloscope = arrangement.ShowsRfOscilloscope;
        SetRowHeight(RfAdcRow, showRfOscilloscope ? new GridLength(1, GridUnitType.Star) : new GridLength(0));
        bool revealScope = showRfOscilloscope && RfStage.Visibility != Visibility.Visible;
        RfStage.Visibility = showRfOscilloscope ? Visibility.Visible : Visibility.Collapsed;
        if (revealScope) RefreshSignalScope();
        var showPreview = arrangement.ShowsPreview;
        var showInstruments = arrangement.ShowsInstruments;

        PreviewMonitorHousing.Visibility = showPreview ? Visibility.Visible : Visibility.Collapsed;
        SplitResizeHandle.Visibility = arrangement.ShowsSplitDivider ? Visibility.Visible : Visibility.Collapsed;
        InstrumentsHost.Visibility = showInstruments ? Visibility.Visible : Visibility.Collapsed;
        SetRowHeight(VideoInstrumentsRow, showInstruments ? new GridLength(arrangement.RfWithoutPicture ? 1.2 : 2, GridUnitType.Star) : new GridLength(0));
        var deckSpacing = showRfOscilloscope && showInstruments ? 8 : 0;
        if (InstrumentsDeckContainer.RowSpacing != deckSpacing)
            InstrumentsDeckContainer.RowSpacing = deckSpacing;

        if (!showInstruments)
        {
            SetRowHeight(PreviewStageRow, new GridLength(1, GridUnitType.Star));
            SetRowHeight(SplitDividerRow, new GridLength(0));
            SetRowHeight(InstrumentsStageRow, new GridLength(0));
        }
        else if (showPreview)
        {
            var ratio = Math.Clamp(splitPreviewRatio, 0.35, 0.82);
            SetRowHeight(PreviewStageRow, new GridLength(ratio, GridUnitType.Star));
            SetRowHeight(SplitDividerRow, GridLength.Auto);
            SetRowHeight(InstrumentsStageRow, new GridLength(1.0 - ratio, GridUnitType.Star));
        }
        else
        {
            SetRowHeight(PreviewStageRow, new GridLength(0));
            SetRowHeight(SplitDividerRow, new GridLength(0));
            SetRowHeight(InstrumentsStageRow, new GridLength(1, GridUnitType.Star));
        }

        if (showInstruments)
        {
            var twoColumns = arrangement.ShowsLuma;
            LumaCard.Visibility = twoColumns ? Visibility.Visible : Visibility.Collapsed;
            SetColumnWidth(InstrumentCol0, twoColumns ? new GridLength(56, GridUnitType.Star) : new GridLength(0));
            SetColumnWidth(InstrumentCol1, twoColumns ? new GridLength(44, GridUnitType.Star) : new GridLength(1, GridUnitType.Star));
            var hostSpacing = twoColumns ? 8 : 0;
            if (InstrumentsHost.ColumnSpacing != hostSpacing)
                InstrumentsHost.ColumnSpacing = hostSpacing;

            SplitRightSwitcher.Visibility = arrangement.ShowsInstrumentSwitcher
                ? Visibility.Visible : Visibility.Collapsed;
            ApplySecondaryInstrument(arrangement.PanelInstrument);
        }

        UpdateRfFileSpectrum();
        UpdateMonitorLayout();
    }

    private void SplitResizeHandle_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        if (workspaceLayout != WorkspaceLayoutMode.Split)
            return;

        var totalHeight = MonitorViewport.ActualHeight - SplitResizeHandle.ActualHeight;
        if (totalHeight <= 100)
            return;

        var currentPreviewHeight = splitPreviewRatio * totalHeight;
        var updated = Math.Clamp((currentPreviewHeight + e.Delta.Translation.Y) / totalHeight, 0.35, 0.82);
        if (Math.Abs(updated - splitPreviewRatio) < 0.002)
            return;

        splitPreviewRatio = updated;
        PreviewStageRow.Height = new GridLength(splitPreviewRatio, GridUnitType.Star);
        InstrumentsStageRow.Height = new GridLength(1.0 - splitPreviewRatio, GridUnitType.Star);
    }

    private void SplitResizeHandle_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e) =>
        SettingsChanged();

    private void SplitResizeHandle_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        splitPreviewRatio = 0.63;
        ApplyWorkspaceLayout();
        SettingsChanged();
    }

    private void SplitResizeHandle_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        SplitResizeGrip.Background = ThemeBrush("StudioAccentBrush");

    private void SplitResizeHandle_PointerExited(object sender, PointerRoutedEventArgs e) =>
        SplitResizeGrip.Background = ThemeBrush("StudioHairlineBrush");

    private void ApplySecondaryInstrument(SplitSecondaryInstrument instrument)
    {
        SplitRightSwitcher.SetActive(instrument);

        VectorBody.Visibility = instrument == SplitSecondaryInstrument.Vector ? Visibility.Visible : Visibility.Collapsed;
        SpectrumBody.Visibility = instrument == SplitSecondaryInstrument.Spectrum ? Visibility.Visible : Visibility.Collapsed;
        UpdateRfSpectrumSource();
        if (IsRfActive && instrument == SplitSecondaryInstrument.Spectrum && !ShowRfPcmSpectrum && displayedRfMeasurement is { } reading)
            PaintRfSpectrum(reading, force: true);
        EventsBody.Visibility = instrument == SplitSecondaryInstrument.Events ? Visibility.Visible : Visibility.Collapsed;
        EventsToolbar.Visibility = instrument == SplitSecondaryInstrument.Events && EffectiveWorkspaceLayout == WorkspaceLayoutMode.Events
            ? Visibility.Visible : Visibility.Collapsed;

        UpdateSecondaryInstrumentHeader(instrument);
    }

    private void ApplySafeAreaOverlay()
    {
        SafeAreaOverlay.Visibility = showSafeArea && (!IsRfActive || previewBitmap is not null) && PreviewPlaceholder.Visibility == Visibility.Collapsed
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateNtsc480GuideLayout();
        SyncFullscreenPreviewWindow();
    }

    private void MonitorViewport_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateMonitorLayout();

    private void PreviewMonitorHousing_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        previewBoxWidth = e.NewSize.Width;
        previewBoxHeight = e.NewSize.Height;
        UpdateMonitorLayout();
    }

    private void UpdateMonitorLayout()
    {
        var surface = PreviewGeometry.FitSurface(previewBoxWidth, previewBoxHeight, previewAspectRatio, padding: 14);
        if (surface.Width > 0 && surface.Height > 0)
        {
            PreviewSurface.Width = surface.Width;
            PreviewSurface.Height = surface.Height;
            UpdateNtsc480GuideLayout();
        }
        fullscreenWindow?.UpdateGeometry(previewAspectRatio, showSafeArea, NtscGuideEnabled, CurrentGuideRaster);
    }

    private void UpdatePreviewAspectRatio(int width, int height)
    {
        lastSignalWidth = width;
        lastSignalHeight = height;
        var aspectRatio = PreviewGeometry.DisplayAspectRatio(previewAspectMode, width, height, decodedDisplayAspectRatio);
        if (Math.Abs(previewAspectRatio - aspectRatio) < 0.001)
            return;

        previewAspectRatio = aspectRatio;
        UpdateMonitorLayout();
    }

    private void UpdatePreviewForSelection()
    {
        if (captureTask is not null || loading || !settingsReady)
            return;
        if (IsTestSignalActive)
        {
            UpdatePreviewAspectRatio(TestSignal.Mode.Width, TestSignal.Mode.Height);
            return;
        }
        if (!IsDeckLinkActive)
            return;

        var device = deckLinkInspector.SelectedDevice;
        var source = deckLinkInspector.SelectedVideoSource;
        var selectedMode = deckLinkInspector.SelectedMode;
        var selection = (device?.PersistentId, device?.Index, source?.Id, selectedMode?.Id, deckLinkInspector.SelectedVideoFormat);
        if (previewSelection == selection)
            return;

        previewSelection = selection;
        observedPreviewMode = null;
        var mode = selectedMode?.Id is { } id
            ? source?.ModesFor(deckLinkInspector.SelectedVideoFormat).FirstOrDefault(candidate => candidate.Id == id) : null;
        ResetPreview(null);
        UpdatePreviewScanMode(mode?.IsInterlaced);
        UpdatePreviewAspectRatio(mode?.Width ?? 0, mode?.Height ?? 0);
        if (selectedMode is { Id: null })
            _ = RefreshDetectedPreviewModeAsync();
    }

    private async Task RefreshDetectedPreviewModeAsync()
    {
        if (checkingDetectedMode || captureTask is not null || vancScanTask is not null || loading || closing || !IsDeckLinkActive ||
            deckLinkInspector.SelectedMode is not { Id: null } ||
            deckLinkInspector.SelectedDevice is not { } device ||
            deckLinkInspector.SelectedVideoSource is not { } source)
            return;

        var selection = previewSelection;
        checkingDetectedMode = true;
        try
        {
            var id = await Task.Run(() => DeckLinkCapture.GetLockedVideoInputMode(device, source.Id));
            if (!closing && captureTask is null && vancScanTask is null && previewSelection == selection)
                UpdateObservedPreviewMode(id is null ? null :
                    source.ModesFor(deckLinkInspector.SelectedVideoFormat).FirstOrDefault(candidate => candidate.Id == id));
        }
        catch (COMException)
        {
        }
        finally
        {
            checkingDetectedMode = false;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ((FrameworkElement)sender).Loaded -= OnLoaded;
        RootShell.ActualThemeChanged += (_, _) => RefreshDynamicThemeBrushes();
        await RestoreSettingsAsync();
        if (closing)
            return;
        MountActiveModuleSlots();
        ApplyModuleCapabilities();
        UpdateTitleBarTheme();
        UpdateNavigationStyles();
        ApplyWorkspaceLayout();
        UpdateInspectorLayout();
        ApplySafeAreaOverlay();
        ApplyPreviewOptionsToUi();
        UpdateScopeModeButtons();
        RenderSourceRackList();
        RefreshToolchainDiagnostics();
        if (IsDeckLinkActive)
            await RefreshDevicesAsync();
        else
        {
            UpdateControls();
            ShowInputSelectionStatus();
        }
        if (closing)
            return;
        storageTimer.Start();
        detectedModeTimer.Start();
        await RefreshStorageAsync();
    }

    private async Task RefreshDevicesAsync()
    {
        if (loading || pickingOutput || captureTask is not null || vancScanTask is not null || qcStop is not null)
            return;

        SavePendingSettings();
        loading = true;
        UpdateControls();
        if (IsDeckLinkActive)
            SetStatus("CheckingDevices", "CheckingDeckLink");
        try
        {
            var result = await Task.Run(() => DeckLink.ScanDevices(includeCapabilities: true));
            deckLinkScanned = true;
            if (closing)
                return;

            sdkVersion = result.ApiVersion ?? "";
            RenderApiVersion();
            var devices = result.Devices.Where(device => device.HasVideoInput).ToArray();
            deckLinkInspector.SetDevices(
                devices,
                settings.DeckLink.DeviceId,
                settings.DeckLink.DeviceName,
                settings.DeckLink.VideoSource,
                settings.DeckLink.AudioSource,
                settings.DeckLink.ModeSelected,
                settings.DeckLink.ModeId);
            loading = false;
            UpdateControls();
            UpdateRecordingFilenamePreview();
            if (!IsDeckLinkActive)
                return;

            switch (result.Availability)
            {
                case DeckLinkAvailability.UnsupportedPlatform:
                    SetStatus("DeckLinkUnavailable", "DeckLinkUnsupportedPlatform");
                    break;
                case DeckLinkAvailability.DriverUnavailable:
                    SetStatus("DeckLinkUnavailable", "DeckLinkDriverUnavailable", InfoBarSeverity.Warning);
                    break;
                default:
                    if (devices.Length == 0)
                        SetStatus("NoDevice", "ConnectDevice", InfoBarSeverity.Warning);
                    else
                        ShowInputSelectionStatus();
                    break;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or InvalidCastException)
        {
            if (closing)
                return;

            sdkVersion = "";
            RenderApiVersion();
            deckLinkInspector.SetDevices(null, null, null, null, null, false, null);
            if (IsDeckLinkActive)
                SetStatus("ScanFailed", () => ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            loading = false;
            if (!closing)
                UpdateControls();
        }
    }

    private void OutputPath_TextChanged(object sender, TextChangedEventArgs e)
    {
        _ = VerifyOutputFolderAsync();
        LiveMediaInspector?.NotifyOutputFolderChanged();
        UpdateRecordingFilenamePreview();
        UpdateControls();
        SettingsChanged();
    }

    private void RecordingLabelBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateRecordingFilenamePreview();
        SettingsChanged();
    }

    private void UpdateRecordingFormat()
    {
        UpdateRecordingFilenamePreview();
        UpdateControls();
        SettingsChanged();
        if (!loading && captureTask is null && IsDeckLinkActive)
            ShowInputSelectionStatus();
    }

    private void UpdateRecordingFilenamePreview()
    {
        var label = GetRecordingLabel();
        UpdateRecordingEncodingControls();
        if (LiveMediaInspector is { } inspector)
        {
            RecordingFilenamePreview.Text = inspector.BuildFilenamePreview(label)
                ?? (RecordingFileNaming.SanitizeLabel(label) is { Length: > 0 } sanitizedLabel
                    ? $"{sanitizedLabel}_CaptureRack_YYYYMMDD_HHmmss"
                    : "CaptureRack_YYYYMMDD_HHmmss");
            return;
        }

        var sanitized = RecordingFileNaming.SanitizeLabel(label);
        var samplePrefix = sanitized.Length == 0 ? "CaptureRack_YYYYMMDD_HHmmss" : $"{sanitized}_CaptureRack_YYYYMMDD_HHmmss";
        if (IsRfActive)
        {
            RecordingFilenamePreview.Text = rfInspector.IsPlayback ? "" : samplePrefix + rfInspector.Selection?.Suffix;
            return;
        }
        if (SupportsSoftwareOutput && SelectedRecordingOutput != RecordingOutput.Native)
        {
            var tag = ReadRecordingEncoding(validate: false).FileTagForAudioChannels(RecordingAudioChannels);
            RecordingFilenamePreview.Text = $"{samplePrefix}_{tag}{RecordingFileNaming.PreviewExtensions(RecordingEncoding.ContainerExtensions)}";
            return;
        }
        if (!HasLiveCapture)
        {
            RecordingFilenamePreview.Text = samplePrefix;
            return;
        }
        var videoTag = RecordingVideoFormat == CapturePixelFormat.Uyvy ? "8bit-Uncompressed" : "10bit-Uncompressed";
        var channels = ActiveDeckLinkAudioChannels;
        var audioTag = BuildPcmAudioTag(RecordingAudioFormat, channels);
        RecordingFilenamePreview.Text = $"{samplePrefix}_{videoTag}_{audioTag}.mov";
    }

    private static string BuildPcmAudioTag(CaptureAudioFormat format, uint channels)
    {
        var bits = format == CaptureAudioFormat.Pcm32 ? "32bit" : "16bit";
        return channels > 2 ? $"{bits}-{channels}ch-PCM" : $"{bits}-PCM";
    }

    private async void BrowseButton_Click(object sender, RoutedEventArgs e) => await BrowseOutputFolderAsync();

    private async Task BrowseOutputFolderAsync()
    {
        if (!workspaceCommands.CanChooseOutput || pickingOutput || closing)
            return;
        pickingOutput = true;
        UpdateControls();
        try
        {
            var picker = new FolderPicker(AppWindow.Id);
            var result = await picker.PickSingleFolderAsync();
            if (result is not null && !closing)
                OutputPath.Text = result.Path;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (!closing)
            {
                ShowSettingsError("FolderError", ex.Message);
                SetStatus("FolderError", () => ex.Message, InfoBarSeverity.Error);
            }
        }
        finally
        {
            pickingOutput = false;
            if (!closing)
                UpdateControls();
        }
    }

    private void ShowInputSelectionStatus()
    {
        if (IsTestSignalActive)
        {
            SetStatus("Idle", "PreviewBeforeRecording");
            return;
        }

        if (LiveMediaSource is { } media)
        {
            SetStatus("Idle", media.CanStart ? "PreviewBeforeRecording" : "SelectInputs");
            return;
        }
        if (IsRfActive)
        {
            SetStatus("Idle", "RfReadyHint");
            return;
        }
        if (!IsDeckLinkActive)
        {
            SetStatus("BackendPlannedStatus", "PlannedBackendStageNotice", InfoBarSeverity.Informational);
            return;
        }

        if (deckLinkInspector.SelectedDevice is { } device &&
            (device.VideoSources.Count == 0 || device.AudioSources.Count == 0))
        {
            SetStatus("InputsUnavailable", "NoInputRoutes", InfoBarSeverity.Warning);
        }
        else if (deckLinkInspector.SelectedVideoSource is { } video &&
            video.ModesFor(deckLinkInspector.SelectedVideoFormat).Count == 0)
        {
            SetStatus("NoModes", "ChooseModeSource", InfoBarSeverity.Warning);
        }
        else
        {
            SetStatus("Idle", workspaceCommands.PreviewOrPlayback.Enabled
                ? "PreviewBeforeRecording"
                : "SelectInputs");
        }
    }

    private void PlaceholderStartButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsRfActive && rfInspector.IsPlayback && rfInspector.PlaybackFile is null)
        {
            OpenRfPlaybackFile();
            return;
        }
        StartButton_Click(sender, e);
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsRfActive)
        {
            if (rfSession.PreviewActive)
            {
                rfSession.StopPreview();
                UpdateControls();
            }
            else if (workspaceCommands.PreviewOrPlayback.Enabled && rfInspector.IsPlayback && rfInspector.PlaybackFile is { } file)
                await StartRfPreviewAsync(null, file);
            else if (workspaceCommands.PreviewOrPlayback.Enabled && rfInspector.Selection is { } request) await StartRfPreviewAsync(request);
            return;
        }
        if (LiveMediaSource is { } media)
        {
            if (media.IsCapturing)
                media.StopPreview();
            else
                await StartDecodedMediaAsync(media);
            return;
        }
        if (captureTask is not null)
        {
            captureStop?.Cancel();
            SetStatus("StoppingPreview", "ReleasingInput");
            UpdateControls();
            return;
        }

        await RunPreviewAsync();
    }

    private async void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (qcStop is not null)
            return;
        if (IsRfActive)
        {
            if (rfInspector.IsPlayback) return;
            if (rfSession.RecordingActive) { rfSession.StopRecording(); UpdateControls(); }
            else if (rfInspector.Selection is { } selected)
            {
                var directory = OutputPath.Text.Trim();
                var exists = Path.IsPathFullyQualified(directory) && await Task.Run(() => Directory.Exists(directory));
                if (closing || !IsRfActive || rfInspector.IsPlayback || rfSession.RecordingActive)
                    return;
                verifiedOutputFolder = directory;
                verifiedOutputFolderExists = exists;
                if (!exists)
                {
                    SetStatus("ChooseOutput", "ExistingOutput", InfoBarSeverity.Warning);
                    UpdateControls();
                    if (!IsInspectorOpen)
                        ToggleInspector();
                    return;
                }
                await RecordRfAsync(selected);
            }
            return;
        }
        if (LiveMediaSource is { } media)
        {
            await RecordDecodedMediaAsync(media);
            return;
        }

        if (recordingSession)
            await FinishRecordingAsync();
        else
            await BeginRecordingAsync();
    }

    private void CancelQcButton_Click(object sender, RoutedEventArgs e) => CancelActiveQc();

    private void CancelActiveQc()
    {
        if (qcStop is { IsCancellationRequested: false } stop)
        {
            stop.Cancel();
            SetStatus("CancellingQc", "QcFinishing");
            UpdateControls();
        }
    }

    private void TogglePreview_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activePage == ActiveAppPage.Capture && workspaceCommands.PreviewOrPlayback.Enabled)
        {
            StartButton_Click(StartButton, new RoutedEventArgs());
            args.Handled = true;
        }
    }

    private void ToggleRecord_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activePage == ActiveAppPage.Capture && workspaceCommands.Recording.Enabled)
        {
            RecordButton_Click(RecordButton, new RoutedEventArgs());
            args.Handled = true;
        }
    }

    private void LayoutFocus_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activePage == ActiveAppPage.Capture && !previewFullscreen)
        {
            SetWorkspaceLayout(WorkspaceLayoutMode.Focus, saveIfDefaultable: true);
            args.Handled = true;
        }
    }

    private void LayoutSplit_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activePage == ActiveAppPage.Capture && !previewFullscreen)
        {
            SetWorkspaceLayout(WorkspaceLayoutMode.Split, saveIfDefaultable: true);
            args.Handled = true;
        }
    }

    private void LayoutScopes_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activePage == ActiveAppPage.Capture && !previewFullscreen && ActiveWorkspaceCapabilities.SupportsVideoScopes)
        {
            SetWorkspaceLayout(WorkspaceLayoutMode.Scopes, saveIfDefaultable: false);
            args.Handled = true;
        }
    }

    private void LayoutSpectrum_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activePage == ActiveAppPage.Capture && !previewFullscreen && ActiveWorkspaceCapabilities.SupportsAudioSpectrum)
        {
            SetWorkspaceLayout(WorkspaceLayoutMode.Spectrum, saveIfDefaultable: false);
            args.Handled = true;
        }
    }

    private void LayoutEvents_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activePage == ActiveAppPage.Capture && !previewFullscreen && ActiveWorkspaceCapabilities.SupportsEvents)
        {
            SetWorkspaceLayout(WorkspaceLayoutMode.Events, saveIfDefaultable: false);
            args.Handled = true;
        }
    }

    private void ToggleAudioMonitor_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activePage != ActiveAppPage.Capture || (!HasLiveCapture && !RfHasAudio) || !ActiveWorkspaceCapabilities.SupportsLocalAudioMonitor || AnyDropdownOpen())
            return;

        if (RootShell.XamlRoot is { } root)
        {
            if (VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is not ToolTip))
                return;
            var focused = FocusManager.GetFocusedElement(root);
            if (focused is TextBox or NumberBox or RichEditBox or PasswordBox or AutoSuggestBox or ComboBox or ComboBoxItem)
                return;
        }

        ToggleAudioMonitor();
        args.Handled = true;
    }

    private void ToggleInspector_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!previewFullscreen)
        {
            ToggleInspector();
            args.Handled = true;
        }
    }

    private async Task BeginRecordingAsync()
    {
        if (!previewReady || displayedStats?.CanStartRecording != true || !CanRecordSelectedAudio ||
            captureStop is not { IsCancellationRequested: false } ||
            previewRecorder is not { } recorder || recordingTransition)
            return;

        var directory = OutputPath.Text.Trim();
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
        {
            if (previewFullscreen)
                SetPreviewFullscreen(false);
            holdRecordingStatus = true;
            UpdateLivePreviewStatus();
            SetStatus("ChooseOutput", "ExistingOutput", InfoBarSeverity.Warning);
            if (!IsInspectorOpen)
                ToggleInspector();
            return;
        }

        recordingTransition = true;
        SetStatus("StartingRecording", SelectedRecordingOutput == RecordingOutput.Native ? "OpeningMov" : "EncodingLive");
        UpdateControls();
        try
        {
            var encoding = ReadRecordingEncoding();
            var videoTag = RecordingVideoFormat == CapturePixelFormat.Uyvy ? "8bit-Uncompressed" : "10bit-Uncompressed";
            var audioFormat = RecordingAudioFormat;
            var audioChannels = displayedStats?.AudioChannels ?? ActiveDeckLinkAudioChannels;
            var audioTag = BuildPcmAudioTag(audioFormat, audioChannels);
            var label = GetRecordingLabel();
            var source = IsTestSignalActive
                ? ("CaptureRack test signal", "Built-in", SelectedTestScenario.ToString(),
                    audioChannels > 2 ? $"{audioChannels}-channel test tone" : "Stereo test tone")
                : (deckLinkInspector.SelectedDevice!.Name, $"Blackmagic DeckLink API {sdkVersion}",
                    deckLinkInspector.SelectedVideoSource!.Name, deckLinkInspector.SelectedAudioSource!.Name);
            var now = DateTime.Now;
            var opened = await Task.Run(() =>
            {
                var path = encoding.IsSoftware
                    ? Path.Combine(directory, $"{RecordingFileNaming.BuildPrefix(label, now)}_{encoding.FileTagForAudioChannels((int)audioChannels)}.mkv")
                    : RecordingFileNaming.BuildMovPath(directory, label, now, videoTag, audioTag);
                return (Path: path, Started: recorder.Start(path, audioFormat, encoding));
            });
            if (captureTask is null)
                throw new InvalidOperationException(L("PreviewStoppedOpening"));
            recordingStarted = opened.Started;
            recordingInput = source;
            statusFilePath = opened.Path;
            recordingSession = true;
            displayedRecordingSeconds = 0;
            RecordingElapsed.Text = "00:00:00";
            recordingClock.Restart();
            UpdateRecordingIndicator(active: true);
            SetStatus("RecordingActive", encoding.IsSoftware ? "EncodingLive" : "WritingMov");
            SyncFullscreenPreviewWindow();
        }
        catch (Exception ex) when (IsSessionError(ex))
        {
            SetStatus("RecordingStartFailed", () => ex.Message, InfoBarSeverity.Error);
            holdRecordingStatus = true;
        }
        finally
        {
            recordingTransition = false;
            UpdateControls();
            CloseAfterRecordingIfRequested();
        }
    }

    private async Task FinishRecordingAsync(string? captureError = null)
    {
        if (!recordingSession || recordingTransition || previewRecorder is not { } recorder)
            return;

        recordingTransition = true;
        StopRecordingClock();
        var stopped = DateTimeOffset.UtcNow;
        if (Path.GetExtension(statusFilePath) == ".mkv")
            SetStatus("StopRecording", "QcFinishing");
        else
            SetStatus("FinalizingMov", "WritingIndex");
        UpdateControls();
        try
        {
            var stats = await Task.Run(() => recorder.Finish(captureError));
            var log = CaptureQcLog.Create(stats, recordingStarted, stopped, recordingInput.Device,
                recordingInput.Driver, recordingInput.Video, recordingInput.Audio, captureError);
            if (IsTestSignalActive)
            {
                var published = stats.Recording!.Path;
                statusFilePath = published;
                SetStatus("RecordingSaved", () => published);
                _ = QueueTestSignalQcAsync(published, log);
            }
            else if (!await RunMediaQcFileAsync(stats.Recording!.Path, log))
                closeAfterQc = false;
        }
        catch (Exception ex) when (IsSessionError(ex))
        {
            closeAfterQc = false;
            if (statusFilePath is { } target && Path.GetExtension(target) == ".mkv" &&
                !File.Exists(target) && File.Exists(target + ".partial.mkv"))
                statusFilePath = target + ".partial.mkv";
            SetStatus("RecordingFailed", () => ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            recordingTransition = false;
            recordingSession = false;
            holdRecordingStatus = true;
            UpdateControls();
            CloseAfterRecordingIfRequested();
        }
    }

    private void CloseAfterRecordingIfRequested()
    {
        if (!closeAfterQc)
            return;

        closeAfterQc = false;
        DispatcherQueue.TryEnqueue(() => Close());
    }

    private async Task RunPreviewAsync()
    {
        do
        {
            restartPreviewRequested = false;
            await RunPreviewSessionAsync();
        }
        while (restartPreviewRequested && !closing);
    }

    private async Task RunPreviewSessionAsync()
    {
        if (closing || pickingOutput || captureTask is not null || vancScanTask is not null || !HasLiveCapture ||
            (IsDeckLinkActive && !deckLinkInspector.HasCompleteSelection))
            return;

        using var stop = new CancellationTokenSource();
        captureStop = stop;
        var recorder = new PreviewRecorder { ReadAudioFromUi = true };
        previewRecorder = recorder;
        holdRecordingStatus = false;
        liveSignal = default;
        lastMissingFrames = 0;
        using var feed = new PreviewFeed
        {
            DeinterlaceMode = previewDeinterlace,
            ColorMatrix = previewColorMatrix,
            ScopeWaveformMode = scopeWaveformMode
        };
        using var audioMonitor = new LocalAudioMonitor
        {
            Enabled = audioMonitorEnabled,
            Volume = audioMonitorVolume
        };
        activeAudioMonitor = audioMonitor;
        ResetPreview(feed);
        ResetMonitoring();
        ApplyPreviewSettingsToLiveFeed();
        StartPreviewClock();
        ShowCounts(new CaptureStats());
        SetStatus("StartingPreview", "OpeningInput");
        var dispatcher = DispatcherQueue;
        void Publish(DeckLinkProgress update) => dispatcher.TryEnqueue(() =>
        {
            if (!closing && ReferenceEquals(captureStop, stop) && !stop.IsCancellationRequested)
                ShowCapture(update.Mode, update.Stats);
        });

        var run = CreatePreviewRunner(feed, recorder, audioMonitor, Publish, stop.Token);
        var task = Task.Factory.StartNew(run,
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        captureTask = task;
        UpdateControls();
        try
        {
            var stats = await task;
            if (closing)
                return;
            ShowCounts(stats);
            if (recordingTransition)
                return;
            if (recordingSession)
                await FinishRecordingAsync();
            else if (stats.Error is { } error)
            {
                restartPreviewRequested = false;
                SetStatus("PreviewFailed", () => error, InfoBarSeverity.Error);
            }
            else if (!restartPreviewRequested)
                SetStatus("PreviewStopped", "LastCounters");
        }
        catch (Exception ex) when (IsSessionError(ex))
        {
            restartPreviewRequested = false;
            if (!closing && !recordingTransition)
            {
                if (recordingSession)
                    await FinishRecordingAsync(ex.Message);
                else
                    SetStatus("PreviewFailed", () => ex.Message, InfoBarSeverity.Error);
            }
        }
        finally
        {
            StopPreviewClock();
            if (!closing)
            {
                PresentPreview();
                ShowVideoScopes();
            }
            preview = null;
            previewFrame = null;
            activeAudioMonitor = null;
            captureTask = null;
            captureStop = null;
            previewReady = false;
            if (!recordingTransition)
            {
                StopRecordingClock();
                recordingSession = false;
                previewRecorder = null;
            }
            if (!closing)
            {
                ResetAudioMonitorRoute();
                UpdateControls();
            }
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        CompositionTarget.Rendering -= RenderRfFrame;
        rfSeekDebounce.Stop();
        closing = true;
        CloseFullscreenPreviewWindow(suppressRestore: true);
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (rfSession.RecordingActive || rfSession.PreviewActive)
        {
            e.Cancel = true;
            if (!finishingMediaForClose)
            {
                finishingMediaForClose = true;
                await rfSession.StopForCloseAsync();
                DispatcherQueue.TryEnqueue(() => Close());
            }
            return;
        }
        if (previewFullscreen)
        {
            var willDeferClose = LiveMediaSource is { IsCapturing: true } or { IsRecording: true } ||
                qcStop is not null || recordingTransition || recordingSession || closing;
            CloseFullscreenPreviewWindow(suppressRestore: !willDeferClose);
        }

        if (LiveMediaSource is { IsCapturing: true } or { IsRecording: true })
        {
            e.Cancel = true;
            if (!finishingMediaForClose)
            {
                finishingMediaForClose = true;
                await LiveMediaSource!.StopForCloseAsync();
                DispatcherQueue.TryEnqueue(() => Close());
            }
            return;
        }

        if (qcStop is { } qc)
        {
            e.Cancel = true;
            closeAfterQc = true;
            qc.Cancel();
            SetStatus("CancellingQc", "QcFinishing");
            UpdateControls();
            return;
        }
        if (recordingTransition || recordingSession)
        {
            e.Cancel = true;
            closeAfterQc = true;
            if (!recordingTransition)
                await FinishRecordingAsync();
            return;
        }

        if (closing)
        {
            e.Cancel = !clipChecks.Completion.IsCompleted || !rfQcTail.IsCompleted || !probingRfFile.IsCompleted || !retiringRfReader.IsCompleted ||
                captureTask is { IsCompleted: false } || vancScanTask is { IsCompleted: false };
            return;
        }

        SavePendingSettings(synchronous: true);
        settingsSaveTimer.Stop();
        storageTimer.Stop();
        detectedModeTimer.Stop();
        closing = true;
        rfFileProbe?.Cancel();
        RetireRfFileMonitor();
        StopPreviewClock();
        var task = (Task?)captureTask ?? vancScanTask;
        if (!clipChecks.Completion.IsCompleted) task = Task.WhenAll(task ?? Task.CompletedTask, clipChecks.Completion);
        if (!rfQcTail.IsCompleted) task = Task.WhenAll(task ?? Task.CompletedTask, rfQcTail);
        if (!retiringRfReader.IsCompleted) task = Task.WhenAll(task ?? Task.CompletedTask, retiringRfReader);
        if (!probingRfFile.IsCompleted) task = Task.WhenAll(task ?? Task.CompletedTask, probingRfFile);
        if (task is null)
        {
            bitmapPixels?.Dispose();
            return;
        }

        e.Cancel = true;
        captureStop?.Cancel();
        vancScanStop?.Cancel();
        UpdateControls();
        try
        {
            await task;
        }
        catch (Exception ex) when (IsSessionError(ex) || ex is OperationCanceledException)
        {
        }

        bitmapPixels?.Dispose();
        DispatcherQueue.TryEnqueue(() => Close());
    }

    private async Task PickAndCheckMediaFileAsync()
    {
        if (!workspaceCommands.CanCheckFile)
            return;

        pickingOutput = true;
        UpdateControls();
        PickFileResult? file;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id) { Title = L("CheckMediaFile") };
            foreach (var extension in OfflineFileQc.SupportedExtensions)
                picker.FileTypeFilter.Add(extension);
            file = await picker.PickSingleFileAsync();
        }
        catch (Exception ex) when (IsSessionError(ex))
        {
            if (!closing)
                SetStatus("CheckMovOpenFailed", () => ex.Message, InfoBarSeverity.Error);
            return;
        }
        finally
        {
            pickingOutput = false;
            if (!closing)
                UpdateControls();
        }

        if (file is not null && !closing)
        {
            NavigateToPage(ActiveAppPage.QcCenter);
            await RunMediaQcFileAsync(file.Path);
            CloseAfterRecordingIfRequested();
        }
    }

    private async Task RecoverPartialMkvAsync()
    {
        if (!workspaceCommands.CanCheckFile || closing)
            return;

        pickingOutput = true;
        UpdateControls();
        PickFileResult? sourceFile = null;
        PickFileResult? saveFile = null;
        try
        {
            var openPicker = new FileOpenPicker(AppWindow.Id) { Title = L("MkvRecoverPickTitle") };
            openPicker.FileTypeFilter.Add(".mkv");
            sourceFile = await openPicker.PickSingleFileAsync();
            if (sourceFile is null || closing)
                return;

            var srcName = Path.GetFileName(sourceFile.Path);
            var suggested = srcName.EndsWith(".partial.mkv", StringComparison.OrdinalIgnoreCase)
                ? srcName[..^".partial.mkv".Length] + "_recovered.mkv"
                : Path.GetFileNameWithoutExtension(srcName) + "_recovered.mkv";
            var savePicker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = suggested };
            savePicker.FileTypeChoices.Add("Matroska Video", [".mkv"]);
            saveFile = await savePicker.PickSaveFileAsync();
            if (saveFile is null || closing)
                return;
        }
        catch (Exception ex) when (IsSessionError(ex))
        {
            if (!closing)
                SetStatus("MkvRecoverFailed", () => ex.Message, InfoBarSeverity.Error);
            return;
        }
        finally
        {
            pickingOutput = false;
            if (!closing)
                UpdateControls();
        }

        using var cancellation = new CancellationTokenSource();
        qcStop = cancellation;
        activeQcStage = null;
        statusFilePath = saveFile.Path;
        QcCenterPage.BeginRunning(sourceFile.Path, QcEntryKind.TransportStream, L("MkvRecovering"));
        FooterQcStageText.Text = L("MkvRecovering");
        SetStatus("MkvRecovering", () => Path.GetFileName(sourceFile.Path));
        UpdateControls();

        string? recoveredPath = null;
        try
        {
            var recoveredBytes = await Task.Run(() =>
                LiveMatroskaRecovery.RecoverAsync(sourceFile.Path, saveFile.Path, cancellation.Token), cancellation.Token);
            recoveredPath = saveFile.Path;
            SetStatus("MkvRecoverSuccess", () => LocalFormat("MkvRecoverSuccessDetail", recoveredBytes, Path.GetFileName(saveFile.Path)), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SetStatus("QcCancelled", "QcCancelledDetail", InfoBarSeverity.Warning);
        }
        catch (Exception ex) when (IsSessionError(ex) || ex is InvalidDataException)
        {
            SetStatus("MkvRecoverFailed", () => ex.Message, InfoBarSeverity.Error);
            QcCenterPage.ShowArtifactOpenError(ex.Message);
        }
        finally
        {
            qcStop = null;
            QcCenterPage.FinishRunning();
            if (!closing)
                UpdateControls();
        }

        if (recoveredPath is not null && !closing && !closeAfterQc && File.Exists(recoveredPath))
        {
            await RunMediaQcFileAsync(recoveredPath);
        }
        CloseAfterRecordingIfRequested();
    }

    private readonly RecordedClipQcQueue clipChecks = new();
    private int BackgroundQcPendingCount => rfQcPendingCount + clipChecks.Count;
    private string BackgroundQcLabel => LocalFormat(clipChecks.Count == 0 ? "RfQcQueueRunning" : "ClipQcQueueRunning", BackgroundQcPendingCount);

    private async Task QueueTestSignalQcAsync(string path, QcCaptureLog log)
    {
        var entry = new QcSessionHistoryEntry(Guid.NewGuid(), path, Path.GetFileName(path),
            QcEntryKind.Mov, DateTimeOffset.Now, "QcChecking", "", TelemetrySeverity.Info, [], CaptureLog: log);
        var completed = clipChecks.Enqueue(path, CheckAsync);
        PublishBackgroundQcEntry(entry);
        await completed;
        if (!closing)
            UpdateControls();

        async Task CheckAsync()
        {
            try
            {
                var check = new OfflineFileQc(path);
                var result = (OfflineQcResult.Media)await check.RunAsync(log);
                var outcome = QcOutcome.From(result, log);
                entry = entry with
                {
                    TitleKey = outcome.TitleKey,
                    Summary = outcome.Detail.Format(L, settingsCulture),
                    Severity = outcome.Severity switch
                    {
                        QcSeverity.Success => TelemetrySeverity.Normal,
                        QcSeverity.Warning => TelemetrySeverity.Caution,
                        _ => TelemetrySeverity.Danger
                    },
                    Warnings = (string[])[.. outcome.Warnings.Select(w => w.Format(L, settingsCulture))],
                    MovResult = result.Report
                };
            }
            catch (Exception ex)
            {
                entry = entry with { TitleKey = "QcFailed", Summary = ex.Message, Severity = TelemetrySeverity.Danger };
            }
            PublishBackgroundQcEntry(entry);
        }
    }

    private void PublishBackgroundQcEntry(QcSessionHistoryEntry entry)
    {
        latestQcEntry = entry;
        QcCenterPage.PublishBackground(qcHistory, entry, qcStop != null);
        RenderQcSummaryBadge();
        UpdateQcNavBadge();
    }

    private async Task<bool> RunMediaQcFileAsync(string path, QcCaptureLog? log = null)
    {
        if (log is null && clipChecks.Count > 0 && await clipChecks.UsesReportPathsAsync(path))
        {
            return false;
        }
        if (closing || qcStop is not null)
            return false;
        OfflineFileQc check;
        try { check = new(path); }
        catch (ArgumentException ex)
        {
            SetStatus("CheckMovOpenFailed", () => ex.Message, InfoBarSeverity.Error);
            return false;
        }
        var kind = check.Kind switch
        {
            OfflineFileKind.Media => QcEntryKind.Mov,
            OfflineFileKind.Dv => QcEntryKind.Dv,
            _ => QcEntryKind.TransportStream
        };
        bool media = kind == QcEntryKind.Mov;

        using var cancellation = new CancellationTokenSource();
        qcStop = cancellation;
        activeQcStage = null;
        statusFilePath = path;
        QcCenterPage.BeginRunning(path, kind);

        string WithModeChangeNotice(string detail) => log is { InputModeChanged: true }
            ? $"{L("QcWarnInputModeChange")} {detail}" : detail;
        string QcDetail(string detail) => log is null ? detail : WithModeChangeNotice(LocalFormat("SavedQcOutcome", detail));

        void SetMediaProgress(QcStage? stage)
        {
            var key = stage.HasValue ? $"Qc{stage}" : "QcStarting";
            activeQcStage = stage;
            FooterQcStageText.Text = L(key);
            QcCenterPage.UpdateMovStage(stage);
            SetStatus(log is null ? "QcChecking" : "RecordingSaved",
                () => log is null ? L(key) : WithModeChangeNotice(LocalFormat("SavedQcProgress", L(key))),
                log is { InputModeChanged: true } ? InfoBarSeverity.Warning : InfoBarSeverity.Informational);
        }
        if (media)
            SetMediaProgress(null);
        else
        {
            var checking = kind == QcEntryKind.Dv ? "DvChecking" : "TsChecking";
            FooterQcStageText.Text = L(checking);
            SetStatus(checking, checking + "Detail");
        }
        UpdateControls();
        try
        {
            var result = await check.RunAsync(log, stage =>
            {
                if (ReferenceEquals(qcStop, cancellation))
                    SetMediaProgress(stage);
            }, cancellation.Token);
            var outcome = QcOutcome.From(result, log);
            var barSeverity = outcome.Severity switch
            {
                QcSeverity.Success => InfoBarSeverity.Success,
                QcSeverity.Warning => InfoBarSeverity.Warning,
                _ => InfoBarSeverity.Error
            };
            string Detail() => outcome.Detail.Format(L, settingsCulture);
            var entry = QcSessionHistoryEntry.FromResult(path, kind, result, media ? log : null,
                media ? activeQcStage : null, L, settingsCulture, outcome);
            RecordAndDisplayQcEntry(entry);
            if (media)
                SetStatus(outcome.TitleKey, () => QcDetail(Detail()), barSeverity);
            else
                SetStatus(outcome.TitleKey, outcome.Detail.Key, barSeverity);
            return result.Status is QcStatus.Passed or QcStatus.Cancelled;
        }
        catch (Exception ex) when (IsSessionError(ex) || (!media && ex is InvalidDataException))
        {
            var title = QcOutcome.FailureTitle(check.Kind);
            var entry = new QcSessionHistoryEntry(
                Guid.NewGuid(), path, Path.GetFileName(path), kind, DateTimeOffset.UtcNow, title, ex.Message,
                TelemetrySeverity.Danger, media ? BuildMovWarnings(log, null) : [], LastStage: activeQcStage, CaptureLog: log);
            RecordAndDisplayQcEntry(entry);
            SetStatus(title, () => QcDetail(ex.Message), InfoBarSeverity.Error);
            return false;
        }
        finally
        {
            qcStop = null;
            QcCenterPage.FinishRunning();
            if (!closing)
                UpdateControls();
        }
    }

    private void RecordAndDisplayQcEntry(QcSessionHistoryEntry entry)
    {
        latestQcEntry = entry;
        qcHistory.Record(entry);
        QcCenterPage.RenderEntry(entry);
        QcCenterPage.RenderHistory(qcHistory.Entries, entry.Id);
        RenderQcSummaryBadge();
    }

    private IReadOnlyList<string> BuildMovWarnings(QcCaptureLog? capture, QcResult? result) =>
        QcWarningFormatter.BuildMovWarnings(capture, result, L, settingsCulture);

    private async Task OpenQcArtifactAsync(string artifact)
    {
        if (QcCenterPage.DisplayedEntry is not { } entry)
            return;

        try
        {
            QcCenterPage.ClearArtifactOpenError();
            var files = entry.ReportFiles;
            var output = files.MediaPath;
            var path = files.ResolveArtifact(artifact);
            if (artifact == "folder")
            {
                var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(output)!);
                if (await Windows.System.Launcher.LaunchFolderAsync(folder))
                    return;
            }
            else if (path is not null)
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                if (await Windows.System.Launcher.LaunchFileAsync(file))
                    return;

                var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
                var options = new Windows.System.FolderLauncherOptions();
                WinRT.Interop.InitializeWithWindow.Initialize(options, WinRT.Interop.WindowNative.GetWindowHandle(this));
                options.ItemsToSelect.Add(file);
                if (await Windows.System.Launcher.LaunchFolderAsync(folder, options))
                    return;
            }

            QcCenterPage.ShowArtifactOpenError(L("QcOpenError"));
        }
        catch (Exception ex) when (IsSessionError(ex))
        {
            QcCenterPage.ShowArtifactOpenError(ex.Message);
        }
    }

    private async Task SaveStreamReportAsync(QcJsonExport report)
    {
        pickingOutput = true;
        UpdateControls();
        try
        {
            var picker = new FileSavePicker(AppWindow.Id)
            {
                SuggestedFileName = report.SuggestedFileName
            };
            picker.FileTypeChoices.Add("JSON report", [".json"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null || closing)
                return;
            await report.SaveAsync(file.Path, L("TsSaveDifferentFile"));
            QcCenterPage.ShowTsSaveStatus(L("TsJsonSaved"), file.Path, InfoBarSeverity.Success);
        }
        catch (Exception ex) when (IsSessionError(ex))
        {
            QcCenterPage.ShowTsSaveStatus(L("TsJsonSaveFailed"), ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            pickingOutput = false;
            if (!closing)
                UpdateControls();
        }
    }

    private VideoSignal liveSignal;
    private bool holdRecordingStatus;

    private void UpdateObservedPreviewMode(VideoMode? mode, bool isFallback = false)
    {
        if (observedPreviewMode != mode || observedPreviewModeIsFallback != isFallback)
        {
            observedPreviewMode = mode;
            observedPreviewModeIsFallback = isFallback;
            UpdateNtsc480GuideLayout();
            SyncFullscreenPreviewWindow();
            UpdateRecordingEncodingControls();
            UpdateConfigurationStatus();
        }

        if (previewFrame is null)
            UpdatePreviewScanMode(mode?.IsInterlaced);
        if (mode is not null)
            UpdatePreviewAspectRatio(mode.Width, mode.Height);
    }

    private void ShowCapture(VideoMode mode, CaptureStats stats)
    {
        var autoMode = IsDeckLinkActive && deckLinkInspector.SelectedMode is { Id: null };
        var recordingAvailabilityChanged = displayedStats?.CanStartRecording != stats.CanStartRecording ||
            displayedStats?.InputAudioFormat != stats.InputAudioFormat;
        var recordingInCurrentMode = recordingClock.IsRunning && !stats.RecordingModeChanged;
        var activeMode = !autoMode || stats.CanStartRecording || recordingInCurrentMode ? mode : null;
        UpdateObservedPreviewMode(activeMode, autoMode && activeMode is not null && stats.Signal != VideoSignal.Present);
        ShowCounts(stats);
        if (liveSignal != stats.Signal)
        {
            liveSignal = stats.Signal;
            UpdateLivePreviewStatus();
        }
        if (!previewReady || recordingAvailabilityChanged)
        {
            previewReady = true;
            UpdateControls();
        }

        if (recordingSession && !recordingTransition && (stats.RecordingModeChanged || stats.RecordingError is not null))
        {
            _ = FinishRecordingAsync(stats.RecordingError);
            return;
        }

        if (!recordingTransition && !recordingSession && !holdRecordingStatus && qcStop is null)
            ShowLiveSignal();
    }

    private void ShowLiveSignal()
    {
        switch (liveSignal)
        {
            case VideoSignal.NoInput:
                SetStatus("NoInputSignal", IsTestSignalActive ? "TestSignalSimulatedNoInput" :
                    deckLinkInspector.SelectedMode is { Id: null }
                    ? displayedStats?.CanStartRecording == true ? "AutoNoInputRecordable" : "AutoRecordingHint"
                    : "PreviewingNoInput", InfoBarSeverity.Warning);
                break;
            case VideoSignal.Present:
                if (displayedStats?.CanStartRecording == true)
                    SetStatus("SignalPresent", "ReceivingVideo", InfoBarSeverity.Success);
                else
                    SetStatus("WaitingFrames", "AutoRecordingHint");
                break;
            default:
                SetStatus("WaitingFrames", "WaitingFirstFrame");
                break;
        }
    }

    private void StopRecordingClock()
    {
        if (!recordingClock.IsRunning)
            return;

        recordingClock.Stop();
        UpdateRecordingIndicator(active: false);
        UpdateRecordingClock();
    }

    private void RecordingSweepTrack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (recordingClock.IsRunning && Math.Abs(Math.Max(300, e.NewSize.Width) - lastSweepTrackWidth) >= 16)
            StartRecordingSweepAnimation();
    }

    private void StartRecordingSweepAnimation()
    {
        var beamVisual = ElementCompositionPreview.GetElementVisual(RecordingSweepBeam);
        beamVisual.StopAnimation(nameof(Visual.Offset));
        if (!recordingClock.IsRunning || !Controls.StudioFeedback.AnimationsEnabled ||
            !FullscreenRenderPolicy.ShouldRunMainWindowAnimations(PauseMainWindowRendering))
        {
            beamVisual.Offset = Vector3.Zero;
            lastSweepTrackWidth = 0;
            return;
        }

        var trackWidth = (float)Math.Max(300, RecordingSweepTrack.ActualWidth);
        lastSweepTrackWidth = trackWidth;
        var beamWidth = (float)RecordingSweepBeam.Width;
        var compositor = beamVisual.Compositor;
        var linear = compositor.CreateLinearEasingFunction();
        var sweep = compositor.CreateVector3KeyFrameAnimation();
        sweep.InsertKeyFrame(0f, new Vector3(-beamWidth, 0f, 0f));
        sweep.InsertKeyFrame(1f, new Vector3(trackWidth, 0f, 0f), linear);
        sweep.Duration = TimeSpan.FromMilliseconds(2100);
        sweep.IterationBehavior = AnimationIterationBehavior.Forever;
        beamVisual.StartAnimation(nameof(Visual.Offset), sweep);
    }

    private void UpdateRecordingIndicator(bool active)
    {
        var animationsEnabled = Controls.StudioFeedback.AnimationsEnabled &&
            FullscreenRenderPolicy.ShouldRunMainWindowAnimations(PauseMainWindowRendering);

        foreach (var dot in new UIElement[] { RecordingClock.RecordingIndicator, PreviewRecTally.RecTallyDot })
        {
            var visual = ElementCompositionPreview.GetElementVisual(dot);
            visual.StopAnimation(nameof(Visual.Opacity));
            visual.Opacity = 1;
            if (!active || !animationsEnabled)
                continue;

            var pulse = visual.Compositor.CreateScalarKeyFrameAnimation();
            pulse.InsertKeyFrame(0, 1f);
            pulse.InsertKeyFrame(1, 0.30f);
            pulse.Duration = TimeSpan.FromMilliseconds(850);
            pulse.Direction = Microsoft.UI.Composition.AnimationDirection.Alternate;
            pulse.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation(nameof(Visual.Opacity), pulse);
        }

        var reelVisual = ElementCompositionPreview.GetElementVisual(RecordingReelRotor);
        reelVisual.StopAnimation(nameof(Visual.RotationAngleInDegrees));
        reelVisual.CenterPoint = new Vector3(7.5f, 7.5f, 0f);
        reelVisual.RotationAngleInDegrees = 0f;
        if (active && animationsEnabled)
        {
            var compositor = reelVisual.Compositor;
            var spin = compositor.CreateScalarKeyFrameAnimation();
            spin.InsertKeyFrame(0f, 0f);
            spin.InsertKeyFrame(1f, 360f, compositor.CreateLinearEasingFunction());
            spin.Duration = TimeSpan.FromMilliseconds(2200);
            spin.IterationBehavior = AnimationIterationBehavior.Forever;
            reelVisual.StartAnimation(nameof(Visual.RotationAngleInDegrees), spin);
        }

        var bars = new[] { (PreviewRecTally.RecBar1, 460, 0), (PreviewRecTally.RecBar2, 580, 150), (PreviewRecTally.RecBar3, 410, 290) };
        foreach (var (bar, durationMs, delayMs) in bars)
        {
            var visual = ElementCompositionPreview.GetElementVisual(bar);
            visual.StopAnimation("Scale.Y");
            visual.CenterPoint = new Vector3(1f, 10f, 0f);
            visual.Scale = Vector3.One;
            if (!active || !animationsEnabled)
                continue;

            var bounce = visual.Compositor.CreateScalarKeyFrameAnimation();
            bounce.InsertKeyFrame(0f, 0.25f);
            bounce.InsertKeyFrame(0.5f, 1.0f);
            bounce.InsertKeyFrame(1f, 0.35f);
            bounce.Duration = TimeSpan.FromMilliseconds(durationMs);
            bounce.DelayTime = TimeSpan.FromMilliseconds(delayMs);
            bounce.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Scale.Y", bounce);
        }

        PreviewRecFrameGlow.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        var glowVisual = ElementCompositionPreview.GetElementVisual(PreviewRecFrameGlow);
        glowVisual.StopAnimation(nameof(Visual.Opacity));
        glowVisual.Opacity = 1f;
        if (active && animationsEnabled)
        {
            var breathe = glowVisual.Compositor.CreateScalarKeyFrameAnimation();
            breathe.InsertKeyFrame(0f, 0.95f);
            breathe.InsertKeyFrame(1f, 0.42f);
            breathe.Duration = TimeSpan.FromMilliseconds(1300);
            breathe.Direction = Microsoft.UI.Composition.AnimationDirection.Alternate;
            breathe.IterationBehavior = AnimationIterationBehavior.Forever;
            glowVisual.StartAnimation(nameof(Visual.Opacity), breathe);
        }

        RecordingSweepTrack.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        StartRecordingSweepAnimation();

        PreviewRecTally.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        PreviewMonitorHousing.BorderBrush = active
            ? ThemeBrush("StudioRecBrush") : ThemeBrush("StudioMonitorBezelBrush");
        SyncFullscreenPreviewWindow();
    }

    private static void PulseWarningChip(UIElement element)
    {
        if (!Controls.StudioFeedback.AnimationsEnabled)
            return;

        var visual = ElementCompositionPreview.GetElementVisual(element);
        var pulse = visual.Compositor.CreateScalarKeyFrameAnimation();
        pulse.InsertKeyFrame(0f, 1f);
        pulse.InsertKeyFrame(0.35f, 0.55f);
        pulse.InsertKeyFrame(1f, 1f);
        pulse.Duration = TimeSpan.FromMilliseconds(340);
        visual.StartAnimation(nameof(Visual.Opacity), pulse);
    }

    private void UpdateRecordingClock()
    {
        var elapsed = recordingClock.Elapsed;
        var seconds = (long)elapsed.TotalSeconds;
        if (seconds == displayedRecordingSeconds)
            return;

        displayedRecordingSeconds = seconds;
        var text = $"{seconds / 3600:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        RecordingElapsed.Text = text;
        SyncFullscreenPreviewWindow();
    }

    private void ResetPreview(PreviewFeed? feed)
    {
        bitmapPixels?.Dispose();
        bitmapPixels = null;
        previewBitmap = null;
        previewFrame = null;
        rfGuide = null;
        preview = feed;
        if (feed is not null && PauseMainWindowRendering)
            feed.RenderScopes = false;
        displayedPreviewSkips = 0;
        PreviewImage.Source = null;
        previewCaption = null;
        SetPreviewAudio(null);
        PreviewTapeDetail.Visibility = Visibility.Collapsed;
        PreviewPlaceholder.Visibility = Visibility.Visible;
        PreviewHudPill.Visibility = Visibility.Collapsed;
        SafeAreaOverlay.Visibility = Visibility.Collapsed;
        UpdateNtsc480GuideLayout();
        decodedDisplayAspectRatio = 0;
        if (feed is null)
            UpdatePreviewScanMode(null);
        SyncFullscreenPreviewWindow();
    }

    private void PresentPreview() => PresentPreview(preview);

    private void PresentPreview(PreviewFeed? feed)
    {
        if (feed is null || !feed.TryTakeLatest(ref previewFrame) || previewFrame is not { } frame)
            return;

#if REALTIME_RF
        var geometry = (frame.SourceTag as RfPreviewDecoder.FieldPair)?.Geometry;
        if (rfGuide != geometry)
        {
            rfGuide = geometry;
            UpdateNtsc480GuideLayout();
            SyncFullscreenPreviewWindow();
        }
#endif
        UpdatePreviewScanMode(frame.IsInterlaced);
        if (previewBitmap?.PixelWidth != frame.Width || previewBitmap.PixelHeight != frame.Height)
        {
            bitmapPixels?.Dispose();
            previewBitmap = new WriteableBitmap(frame.Width, frame.Height);
            bitmapPixels = previewBitmap.PixelBuffer.AsStream();
            if (!PauseMainWindowRendering)
                PreviewImage.Source = previewBitmap;
            fullscreenWindow?.SetPreviewImage(previewBitmap, frameAvailable: true);
        }
        else if (!PauseMainWindowRendering && !ReferenceEquals(PreviewImage.Source, previewBitmap))
        {
            PreviewImage.Source = previewBitmap;
        }

        decodedDisplayAspectRatio = frame.DisplayAspectRatio;
        UpdatePreviewAspectRatio(frame.SignalWidth, frame.SignalHeight);

        bitmapPixels!.Position = 0;
        bitmapPixels.Write(frame.Pixels, 0, frame.Stride * frame.Height);
        previewBitmap.Invalidate();
        previewCaption = new(frame.NoInput, frame.SignalWidth, frame.SignalHeight,
            frame.SignalFormat ?? (frame.Format == CapturePixelFormat.Bgra ? "—" : DeckLinkCapture.FormatFourCc((uint)frame.Format)),
            frame.SignalScanMode, feed.PresentedSequence);
        if (PreviewPlaceholder.Visibility == Visibility.Visible || PreviewHudPill.Visibility == Visibility.Collapsed)
        {
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
            PreviewPlaceholderSpinner.IsActive = false;
            PreviewPlaceholderSpinner.Visibility = Visibility.Collapsed;
            PreviewPlaceholderIcon.Visibility = Visibility.Visible;
            PreviewHudPill.Visibility = Visibility.Visible;
            ApplySafeAreaOverlay();
        }
        if (!PauseMainWindowRendering)
            RenderPreviewCaption();
        fullscreenWindow?.SetPreviewImage(previewBitmap, frameAvailable: true);
    }

    private void ShowCounts(CaptureStats stats)
    {
        displayedStats = stats;
        displayedPreviewSkips = preview?.SkippedFrames ?? displayedPreviewSkips;
        if (stats.MissingVideoFrames > lastMissingFrames)
            PulseWarningChip(TelemetryStrip);
        lastMissingFrames = stats.MissingVideoFrames;
        RenderCounts(stats);
        ShowMonitoring(stats);
        SetPreviewAudio(stats.AudioInfo);
    }

    private bool CanRecordSelectedAudio => displayedStats?.SupportsRecordingAudioFormat(RecordingAudioFormat) == true;

    private WorkspaceCommands workspaceCommands;

    private bool CanSwitchWorkspaceSource => WorkspaceCommandState.CanSwitch(
        IsCaptureInputActive || vancScanTask is not null || restartPreviewRequested,
        IsCaptureRecording, recordingTransition, qcStop is not null);

    private WorkspaceCommandState ReadCommandState(ILiveMediaSource? media)
    {
        var input = IsRfActive ? rfInspector.IsPlayback ? WorkspaceInputKind.RfFile : WorkspaceInputKind.RfReceiver :
            media is not null ? WorkspaceInputKind.Media : HasLiveCapture ? WorkspaceInputKind.Capture : WorkspaceInputKind.Unavailable;
        var stop = rfSession.PreviewStopping || captureStop is { IsCancellationRequested: true } || media?.IsStopping == true
            ? PreviewStopState.Stopping : IsRfActive || media is not null || captureStop is not null
                ? PreviewStopState.Available : PreviewStopState.Unavailable;
        return new()
        {
            Input = input,
            SettingsReady = settingsReady,
            Closing = closing,
            FinishingForClose = finishingMediaForClose,
            Loading = loading,
            PickingOutput = pickingOutput,
            Scanning = vancScanTask is not null,
            RestartingPreview = restartPreviewRequested,
            RecordingTransition = recordingTransition,
            ForegroundQc = qcStop switch
            {
                null => WorkspaceQcState.Idle,
                { IsCancellationRequested: true } => WorkspaceQcState.Cancelling,
                _ => WorkspaceQcState.Running
            },
            BackgroundQcPending = BackgroundQcPendingCount > 0,
            PreviewActive = IsCaptureInputActive,
            RecordingActive = IsCaptureRecording,
            FinalizingRecording = rfSession.RecordingStopping || media?.IsFinalizing == true,
            PreviewStop = stop,
            SourceReady = IsRfActive ? rfInspector.Ready : media?.CanStart ?? (IsTestSignalActive || deckLinkInspector.HasCompleteSelection),
            OpeningFileOrInspectingField = openingPlayback || inspectingField,
            PreviewReady = IsRfActive ? rfPreviewReady : previewReady,
            SupportsRecording = media?.SupportsRecording != false,
            SourceCanRecord = media?.CanRecord ?? displayedStats?.CanStartRecording == true,
            CanRecordAudio = input == WorkspaceInputKind.Capture && CanRecordSelectedAudio,
            HasRecorder = previewRecorder is not null,
            InvalidBitrate = HasInvalidSoftwareBitrate,
            HasOutputPath = !string.IsNullOrWhiteSpace(OutputPath.Text),
            OutputDirectoryReady = input == WorkspaceInputKind.RfReceiver && !finishingMediaForClose && !closing &&
                !rfSession.RecordingActive && qcStop is null && IsOutputFolderReady()
        };
    }

    private void UpdateControls()
    {
        if (rackShowsRecording != CapturingToFile) RenderSourceRackList();
        UpdateRecordingEncodingControls();
        var media = LiveMediaSource;
        var state = ReadCommandState(media);
        workspaceCommands = state.Evaluate();
        var active = state.PreviewActive;
        var idle = workspaceCommands.Idle;
        var canChangePreviewFormat = IsDeckLinkActive && active && previewReady && !closing && !loading &&
            !pickingOutput && !recordingSession && !recordingTransition && qcStop is null &&
            captureStop is { IsCancellationRequested: false };
        QcCenterPage.CanCheckFile = workspaceCommands.CanCheckFile;
        deckLinkInspector.UpdateEnabledState(idle && IsDeckLinkActive, canChangePreviewFormat,
            canChangePreviewFormat ? displayedStats?.InputAudioFormat : null);
        testSignalInspector.SetEnabled(idle && !recordingTransition);
        var canStart = !active && workspaceCommands.PreviewOrPlayback.Enabled;
        var changingRecording = IsCaptureRecording || recordingTransition;
        var canChooseOutput = workspaceCommands.CanChooseOutput;
        bool fileMode = workspaceCommands.FilePlayback;
        OutputStorageCard.Visibility = fileMode ? Visibility.Collapsed : Visibility.Visible;
        OutputPath.IsEnabled = canChooseOutput;
        RecordingLabelBox.IsEnabled = canChooseOutput;
        BrowseButton.IsEnabled = canChooseOutput;
        RenderCaptureActions();
        StartButton.IsEnabled = workspaceCommands.PreviewOrPlayback.Enabled;
        StartButtonHost.Visibility = StartButton.Visibility = fileMode ? Visibility.Collapsed : Visibility.Visible;
        UpdateRfPlaybackBar(fileMode);
        if (IsRfActive)
        {
            var rfNeedsFile = fileMode && rfInspector.PlaybackFile is null;
            var rfPlaceholderActionAvailable = !active && (rfNeedsFile ? CanOpenRfPlayback : workspaceCommands.PreviewOrPlayback.Enabled);
            PlaceholderStartButton.IsEnabled = rfPlaceholderActionAvailable;
            PlaceholderStartButton.Visibility = rfPlaceholderActionAvailable ? Visibility.Visible : Visibility.Collapsed;
            PlaceholderStartIcon.Glyph = rfNeedsFile ? "\uE8E5" : "\uE768";
            PlaceholderStartLabel.Text = rfNeedsFile ? L("RfOpenFile") : PreviewActionLabel.Text;
        }
        else
        {
            PlaceholderStartButton.IsEnabled = canStart;
            PlaceholderStartButton.Visibility = HasLiveCapture && !active && canStart ? Visibility.Visible : Visibility.Collapsed;
            PlaceholderStartIcon.Glyph = "\uE768";
        }
        if (IsRfActive && previewBitmap is null)
        {
            var rfNeedsFile = fileMode && rfInspector.PlaybackFile is null;
            var rfNoVideo = !RfHasVideoOutput;
            PreviewPlaceholder.Visibility = Visibility.Visible;
            PreviewPlaceholderText.Text = L(rfNeedsFile ? "RfOpenFile" : rfNoVideo ? "RfNoVideoModeTitle" : "WaitingPreview");
            PreviewPlaceholderHint.Text = L(rfNeedsFile ? "RfPlaybackDropHint" : rfNoVideo ? "RfNoVideoModeHint" : "RfReadyHint");
        }
        var waitingForFirstFrame = active && PreviewPlaceholder.Visibility == Visibility.Visible && (!IsRfActive || RfHasVideoOutput) && (media?.HasPreview ?? true);
        PreviewPlaceholderSpinner.IsActive = waitingForFirstFrame;
        PreviewPlaceholderSpinner.Visibility = waitingForFirstFrame ? Visibility.Visible : Visibility.Collapsed;
        PreviewPlaceholderIcon.Visibility = waitingForFirstFrame ? Visibility.Collapsed : Visibility.Visible;
        RecordButtonHost.Visibility = RecordButton.Visibility = workspaceCommands.ShowRecording ? Visibility.Visible : Visibility.Collapsed;
        RecordButton.IsEnabled = workspaceCommands.Recording.Enabled;
        var previewTip = LocalizedReason(workspaceCommands.PreviewOrPlayback);
        CaptureCommands.Visibility = fileMode && !workspaceCommands.ShowRecording ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(StartButtonHost, previewTip);
        ToolTipService.SetToolTip(RfPlayPauseButtonHost, previewTip);
        ToolTipService.SetToolTip(RecordButtonHost, LocalizedReason(workspaceCommands.Recording));
        CancelQcButton.IsEnabled = QcCenterPage.IsCancelEnabled = workspaceCommands.CanCancelQc;
        CancelQcButton.Visibility = workspaceCommands.ShowCancelQc ? Visibility.Visible : Visibility.Collapsed;
        var anyQcActive = workspaceCommands.ShowQcActivity;
        FooterQcActiveSpinner.IsActive = anyQcActive;
        FooterQcActivePill.Visibility = anyQcActive ? Visibility.Visible : Visibility.Collapsed;
        if (qcStop is null && BackgroundQcPendingCount > 0)
            FooterQcStageText.Text = BackgroundQcLabel;
        QcCenterPage.IsCancelVisible = workspaceCommands.ShowCancelQc;
        RecordingClock.Visibility = recordingClock.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        QcResultsButton.Visibility = !changingRecording && !anyQcActive && latestQcEntry is not null
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateNavigationStyles();
        UpdateQcNavBadge();
        UpdateCaptureFooter();
        UpdateLivePreviewStatus();
        UpdatePreviewForSelection();
        UpdateConfigurationStatus();
        SyncFullscreenPreviewWindow();
    }

    private string? LocalizedReason(WorkspaceCommand command) =>
        command.DisabledReasonKey is { } key ? L(key) : null;

    private void UpdateQcNavBadge() =>
        Navigation.ShowQualityBadge(qcStop is not null || BackgroundQcPendingCount > 0, latestQcEntry?.Severity);

    private void UpdateLivePreviewStatus()
    {
        var show = (previewReady || LiveMediaSource?.HasInput == true) && (IsCaptureRecording || recordingTransition || holdRecordingStatus || qcStop is not null);
        LivePreviewStatus.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            LivePreviewStatus.Text = LocalFormat("LivePreviewStatus", L(liveSignal switch
            {
                VideoSignal.NoInput => "NoInputSignal",
                VideoSignal.Present => "SignalPresent",
                _ => "WaitingFrames"
            }));
            if (recordingClock.IsRunning && liveSignal == VideoSignal.NoInput)
                LivePreviewStatus.Text += " · " + L("RecordingNoInput");
        }
        RenderCompactStatus();
    }

    private void SetStatus(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational) =>
        SetStatus(title, () => L(message), severity);

    private void SetStatus(string title, Func<string> message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        statusTitle = title;
        statusMessage = message;
        SignalStatus.Severity = severity;
        RenderStatus();
    }



    private static bool IsSessionError(Exception ex) =>
        ex is COMException or InvalidOperationException or InvalidCastException or IOException or
            UnauthorizedAccessException or ArgumentException or OverflowException or NotSupportedException or System.ComponentModel.Win32Exception;
}
