using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CaptureRack.Audio;
using CaptureRack.App;
using CaptureRack.SignalCapture;
using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace CaptureRack.Uno;

public sealed partial class MainPage : Page
{
    private CancellationTokenSource? runningQc;
    private Task foregroundWork = Task.CompletedTask;
    private string foregroundQcKey = "QcStarting";
    private readonly HashSet<Guid> pendingMediaQc = [];
    private readonly HashSet<Guid> pendingRampQc = [];
    private readonly QcSessionHistory reports = new();
    private bool savingReport;
    private bool fileRequestPending;

    private readonly List<(Task<TestSignalRecording> Opening, Task Check)> clipChecks = [];
    private readonly RecordedClipQcQueue recordedQc = new();
    private readonly StudioRecordingQc recordingQc;
    private Task? closingChecks;
    private readonly StudioPageNavigation pageNavigation = new();
    private bool monitoring => pageNavigation.Workspace == ActiveAppPage.Capture;
    private bool closing;
    private bool loadingDevices;
    private IReadOnlyList<PlaybackDevice> audioOutputs = [];

    private Studio.StudioNavigation Navigation => StudioHeader.Navigation;
    private Button StudioSettingsButton => StudioHeader.OpenSettingsButton;
    private StudioSource selectedSource = StudioSourceCatalog.TestSignal;
    private static readonly StudioSource DesktopCamera = OperatingSystem.IsMacOS()
        ? StudioSourceCatalog.DirectShow with { Id = "macos.avfoundation", Name = "AvCameraName", Description = "AvCameraDescription" }
        : StudioSourceCatalog.DirectShow with
        { Id = "linux.v4l2", Name = "V4l2CameraName", Description = "V4l2CameraDescription" };
    private static readonly IReadOnlyList<StudioSource> Sources = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()
        ? StudioSourceCatalog.All.Select(s => s == StudioSourceCatalog.DirectShow ? DesktopCamera : s).ToArray()
        : StudioSourceCatalog.All;
    private bool rfSelected => selectedSource == StudioSourceCatalog.Rf;
    private bool SourceHasMonitor => DeckLinkReady || selectedSource == DesktopCamera || selectedSource.Support == StudioSourceSupport.Shared ||
        IsMediaInput(selectedSource);
    private static bool IsMediaInput(StudioSource source) => (source == StudioSourceCatalog.DirectShow && MonitorWorkspace.CameraAvailable) ||
        (source == StudioSourceCatalog.FireWire && MonitorWorkspace.FireWireAvailable);
    private readonly StudioInspectorState inspector;

    public MainPage()
    {
        InitializeComponent();
        navigationOwner = MonitorContent.CapturePage;
        MonitorContent.PreferenceWriteStatus += UpdatePreferenceWriteNotice;
        var dispatcher = DispatcherQueue;
        recordingQc = new(action => dispatcher.TryEnqueue(() => { if (!closing) action(); }),
            PublishBackground, StudioLabels.Get, () => StudioLabels.Culture);
        inspector = new(MonitorContent.SpeakerPreferences.InspectorPinned);
        StudioHeader.TitleBarRightInset.Width = new GridLength(0);
        StudioHeader.SourceSelected += SelectSource;
        BindDeckLinkInspector();
        BindDestinationText(RfContent.OutputSettingsCard.OutputPath, MonitorContent.OutputSettingsCard.OutputPath);
        BindDestinationText(RfContent.OutputSettingsCard.RecordingLabelBox, MonitorContent.OutputSettingsCard.RecordingLabelBox);
        SourceInfoStage.SwitchToDeckLinkRequested += (_, _) => SelectSource(StudioSourceCatalog.TestSignal.Id);
        RfContent.RestoreRfSettings(MonitorContent.SpeakerPreferences.Rf ?? new());
        RfContent.RfSettingsChanged += MonitorContent.RememberRfSettings;
        RfContent.ReceiverKindChanged += UpdateMonitorPresentation;
        StudioHeader.SourceRackFlyout.Opening += (_, _) => UpdateSourceHeader();
        StudioSettingsButton.Click += OpenSettings_Click;
        StudioHeader.ToggleInspectorButton.Click += (_, _) =>
        {
            if (pageNavigation.Current != ActiveAppPage.Capture) ShowWorkspace(true);
            ChangeInspector(InspectorAction.Toggle);
        };
        foreach (var workspace in new[] { MonitorContent.CaptureWorkbench, RfContent.CaptureWorkbench })
        {
            workspace.PinInspectorButton.Click += (_, _) => ChangeInspector(InspectorAction.Pin);
            workspace.CloseInspectorButton.Click += (_, _) => ChangeInspector(InspectorAction.Close);
            workspace.InspectorScrim.Tapped += (_, _) => ChangeInspector(InspectorAction.Dismiss);
        }
        RfContent.Footer.FooterStorageButton.Visibility = Visibility.Collapsed;
        foreach (var footer in new[] { MonitorContent.Footer, RfContent.Footer })
        {
            footer.OpenInspectorFromFooterRequested += (_, _) =>
            {
                if (pageNavigation.Current != ActiveAppPage.Capture) ShowWorkspace(true);
                if (!inspector.IsOpen(ActualWidth)) ChangeInspector(InspectorAction.Toggle);
            };
            footer.QcResultsButtonRequested += (_, _) => ShowWorkspace(false);
            footer.QcModeButtonRequested += (_, _) => ShowWorkspace(false);
            footer.CancelQcButtonRequested += (_, _) => CancelActiveQc();
        }
        Navigation.Capture.Click += SelectWorkspace_Click;
        Navigation.QualityControl.Click += SelectWorkspace_Click;
        void SaveSplit(double value)
        {
            RfContent.PreferredSplitRatio = value;
            ChangeDisplay(p => p with { SplitPreviewRatio = Math.Round(value, 3) });
        }
        MonitorContent.SplitRatioCommitted += SaveSplit;
        RfContent.ScopeOptionSelected += tag => ChangeDisplay(p => tag switch
        {
            "Luma" or "RgbParade" => p with { ScopeWaveformMode = tag },
            _ => p with { ScopeLumaScale = tag == "Ire" ? "Ire" : "Code" }
        });
        RfContent.SplitRatioCommitted += SaveSplit;
        RfContent.PreferredSplitRatio = MonitorContent.SpeakerPreferences.SplitPreviewRatio;
        BindMonitorOptions(MonitorContent.Options);
        BindMonitorOptions(RfContent.Options);
        MonitorContent.ToggleSpeaker = RfContent.ToggleSpeaker = ToggleSpeaker;
        SettingsPage.RefreshToolsRequested += (_, _) => RefreshToolchain();
        SettingsPage.OpenSettingsFolderRequested += (_, _) => OpenPreferencesFolder();
        SettingsPage.ShowAboutDescription(typeof(MainPage).Assembly.GetName().Version?.ToString() ?? "");
        SettingsPage.DefaultLayoutChanged += (_, tag) => ChangeDisplay(p => p with { WorkspaceLayout = tag });
        SettingsPage.PreviewAspectChanged += (_, tag) => ChangeDisplay(p => p with { PreviewAspectRatio = tag });
        SettingsPage.PreviewMatrixChanged += (_, tag) => ChangeDisplay(p => p with { PreviewColorMatrix = tag });
        SettingsPage.PreviewDeinterlaceChanged += (_, tag) => ChangeDeinterlace(tag);
        SettingsPage.OutputBackendDescription = OperatingSystem.IsMacOS() ? "Core Audio" :
            OperatingSystem.IsLinux() ? "PulseAudio" : null;
        SettingsPage.ThemeChanged += (_, theme) => ChangeAppearance(theme, StudioLabels.Culture.Name);
        SettingsPage.LanguageChanged += (_, language) => ChangeAppearance(MonitorContent.SpeakerPreferences.Theme, language);
        SettingsPage.AudioOutputChanged += (_, device) => SelectSpeaker(device);
        SettingsPage.AudioOutputsRequested += async (_, _) => await RefreshSpeakerDevicesAsync();
        SettingsPage.BackRequested += (_, _) => CloseSettings();
        ApplyAppearance();
        ConfigureReports();
        var restored = Sources.FirstOrDefault(source => string.Equals(source.Id,
            MonitorContent.SpeakerPreferences.CaptureBackendId, StringComparison.OrdinalIgnoreCase));
        if (restored != null && restored != selectedSource) ApplySource(restored);
        else ShowWorkspace(true);
        RfContent.ClipChanged += UpdateRfClip;
        MonitorContent.CameraRecordingPublished += QueueCameraQc;
        MonitorContent.RecordingStarted += ObserveNewRecording;
        MonitorContent.SourceAvailabilityChanged += UpdateSourceAvailability;
        RfContent.SourceAvailabilityChanged += UpdateSourceAvailability;
        MonitorContent.SourceSignalChanged += UpdateSourceIndicator;
        RfContent.SourceSignalChanged += UpdateSourceIndicator;
        MonitorContent.FinishPreferenceRestore();
    }

    private static void BindDestinationText(TextBox rf, TextBox monitor) =>
        rf.SetBinding(TextBox.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = monitor,
            Path = new PropertyPath(nameof(TextBox.Text)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay,
            UpdateSourceTrigger = Microsoft.UI.Xaml.Data.UpdateSourceTrigger.PropertyChanged
        });

    private bool fullscreen;
    private UnoFullscreenDisplays? displays;

    internal void AttachWindow(Window window)
    {
        var appWindow = window.AppWindow;
        var displayHost = displays = new UnoFullscreenDisplays(appWindow, external =>
        {
            if (rfSelected) RfContent.SetExternalPreview(external);
            else MonitorContent.SetExternalPreview(external);
            UpdateMonitorPresentation();
        }, command =>
        {
            if (closing) return;
            if (command == StudioShortcut.Mute)
            {
                if (rfSelected ? RfContent.HasMonitorAudio : MonitorContent.CurrentCapabilities.SupportsLocalAudioMonitor)
                    ToggleSpeaker();
            }
            else if (rfSelected) RfContent.RunShortcut(command);
            else MonitorContent.RunShortcut(command);
        });
        bool fullDisplayAvailable = false;
        void RefreshPresenter()
        {
            bool full = appWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen;
            StudioHeader.Visibility = full ? Visibility.Collapsed : Visibility.Visible;
            fullscreen = full;
            fullDisplayAvailable = full && displayHost.CanSwitch;
            RfContent.SetFullscreen(full && rfSelected);
            MonitorContent.SetFullscreen(full && SourceHasMonitor && !rfSelected);
            RefreshCaptureFooter();
            ArrangeInspector();
        }
        MonitorContent.ToggleFullscreen = RfContent.ToggleFullscreen = displayHost.Toggle;
        foreach (var commands in new[] { MonitorContent.FullscreenControls, RfContent.FullscreenControls })
        {
            commands.SwitchDisplayButton.Click += (_, _) => displayHost.Switch();
            commands.CanSwitchDisplay = () => fullDisplayAvailable;
        }
        appWindow.Changed += (_, args) => { if (args.DidPresenterChange) RefreshPresenter(); };
        InstallMonitorShortcuts();
    }

    private string? preferenceWriteError;
    private (string Key, string Detail)? settingsNotice;

    private void UpdatePreferenceWriteNotice(string? message)
    {
        preferenceWriteError = message;
        ShowSettingsNotice();
    }

    private (string Key, string Detail)? CurrentSettingsNotice =>
        preferenceWriteError is { } error ? ("SaveError", error) :
        MonitorContent.PreferenceReadError is { } read ? ("ReadError", read) : settingsNotice;

    private string? SettingsNoticeDetail => CurrentSettingsNotice is { Key: "AudioOutputLabel" } audio
        ? string.Format(StudioLabels.Culture, StudioLabels.Get("StudioOutputListError"), audio.Detail)
        : CurrentSettingsNotice?.Detail;

    private void ShowSettingsNotice()
    {
        var notice = CurrentSettingsNotice;
        SettingsPage.ShowNotice(notice is { } value ? StudioLabels.Get(value.Key) : "", SettingsNoticeDetail ?? "",
            notice != null ? InfoBarSeverity.Warning : InfoBarSeverity.Informational, notice != null);
        UpdateInspectorNotice();
    }

    private void UpdateInspectorNotice()
    {
        string? detail = SettingsNoticeDetail;
        var notice = selectedSource == StudioSourceCatalog.DeckLink && UnixDeckLinkAvailable && !scanningDeckLink
            ? DeckLinkInspector.GetNotice(MonitorContent.SpeakerPreferences.DeckLink, detail, deckLinkInput?.IsCapturing == true)
            : InspectorFeedback.Settings(detail);
        var active = rfSelected ? RfContent.CaptureWorkbench : MonitorContent.CaptureWorkbench;
        active.ShowInspectorNotice(notice);
    }

    private bool applyingAppearance;

    private void ApplyAppearance()
    {
        applyingAppearance = true;
        try
        {
            var settings = MonitorContent.SpeakerPreferences;
            StudioLabels.SetLanguage(settings.LanguageOverride);
            RequestedTheme = settings.Theme switch { "Dark" => ElementTheme.Dark, "Light" => ElementTheme.Light, _ => ElementTheme.Default };
            var language = StudioLabels.Culture.Name;
            SettingsPage.ApplyLanguage(StudioLabels.Get, settings.Theme, language, settings.WorkspaceLayout, settings.PreviewDeinterlace, ActiveDeinterlaceLocked, settings.PreviewAspectRatio, settings.PreviewColorMatrix);
            SyncMonitorOptions(languageChanged: true);
            SettingsPage.ShowAudioOutputs(audioOutputs, settings.DeviceId, settings.DeviceName, StudioLabels.Get);
            ShowSettingsNotice();
            RefreshToolchain();
            StudioHeader.ShowPage(pageNavigation.Current);
            Navigation.SetLabels(StudioLabels.Get("CaptureModeTab"), StudioLabels.Get("QcCenterTab"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StudioSettingsButton, StudioLabels.Get("Settings"));
            UpdateSourceHeader();
            var selected = Reports.DisplayedEntry?.Id;
            reports.TransformAll(entry => entry.Relocalize(StudioLabels.Get, StudioLabels.Culture));
            RefreshFooterQc();
            Reports.ApplyLanguage(StudioLabels.Get, StudioLabels.Culture);
            if (runningQc is null && selected is Guid id && reports.Find(id) is { } entry) Reports.RenderEntry(entry);
            Reports.RenderHistory(reports.Entries, selected);
            MonitorContent.ApplyCameraLanguage();
            MonitorContent.ApplyRecordingLanguage();
            RfContent.ApplyDecoderLanguage();
        }
        finally { applyingAppearance = false; }
    }

    private void RefreshToolchain()
    {
        var (ffmpeg, ffprobe) = QcReports.FindTools();
        bool ready = ffmpeg != null && ffprobe != null;
        SettingsPage.ShowToolchainStatus(ready, StudioLabels.Get(ready ? "ToolchainReady" : "ToolchainMissing"),
            ready ? Path.GetDirectoryName(ffmpeg) ?? "" : StudioLabels.Get("QcToolsDetail"));
    }

    private void OpenPreferencesFolder()
    {
        try
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(MonitorWorkspace.PreferencesPath))!;
            Directory.CreateDirectory(folder);
            using var process = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            settingsNotice = ("FolderError", ex.Message);
            ShowSettingsNotice();
        }
    }

    private void ChangeAppearance(string theme, string language)
    {
        if (applyingAppearance) return;
        MonitorContent.SetAppearance(theme, language);
        ApplyAppearance();
    }

    private async void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        if (pageNavigation.Current == ActiveAppPage.Settings)
        {
            CloseSettings();
            return;
        }
        pageNavigation.Select(ActiveAppPage.Settings);
        UpdateNavigation();
        SettingsPage.FocusBack();
        await RefreshSpeakerDevicesAsync();
    }

    private void CloseSettings()
    {
        pageNavigation.Select(pageNavigation.Workspace);
        UpdateNavigation();
        StudioSettingsButton.Focus(FocusState.Programmatic);
    }

    private async Task RefreshSpeakerDevicesAsync()
    {
        if (loadingDevices) return;
        loadingDevices = true;
        settingsNotice = null;
        ShowSettingsNotice();
        IReadOnlyList<PlaybackDevice> devices = [];
        try
        {
            devices = await Task.Run(MonitorContent.SpeakerBackend.ListDevices);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or NotSupportedException or COMException or Win32Exception or DllNotFoundException or
            EntryPointNotFoundException or BadImageFormatException)
        {
            if (!closing)
            {
                settingsNotice = ("AudioOutputLabel", ex.Message);
                ShowSettingsNotice();
            }
        }
        finally
        {
            if (!closing)
            {
                var profile = MonitorContent.SpeakerPreferences;
                audioOutputs = devices;
                SyncMonitorOptions();
                SettingsPage.ShowAudioOutputs(audioOutputs, profile.DeviceId, profile.DeviceName, StudioLabels.Get);
            }
            loadingDevices = false;
        }
    }

    private void UpdateRfClip(RfClipEntry entry)
    {
        if (entry.Stage is RfClipStage.Queued or RfClipStage.Verifying) pendingRampQc.Add(entry.Id);
        else pendingRampQc.Remove(entry.Id);
        UpdateQcHistory(QcSessionHistoryEntry.ForRfClip(entry));
    }

    private void PublishBackground(QcSessionHistoryEntry entry)
    {
        if (entry.TitleKey is "ClipQcQueued" or "QcChecking") pendingMediaQc.Add(entry.Id);
        else pendingMediaQc.Remove(entry.Id);
        UpdateQcHistory(entry);
    }

    private void UpdateQcHistory(QcSessionHistoryEntry entry)
    {
        Reports.PublishBackground(reports, entry, runningQc != null);
        RefreshFooterQc();
    }

    private void RefreshFooterQc()
    {
        var latest = reports.Latest;
        var activity = StudioQcActivity.From(foregroundQcKey, runningQc, pendingMediaQc.Count, pendingRampQc.Count);
        var state = WorkspaceCommandState.GetForegroundQcState(runningQc);
        MonitorContent.SetForegroundQc(state);
        RfContent.SetForegroundQc(state);
        UpdateSourceAvailability();
        Reports.IsCancelEnabled = activity.CanCancel;
        Navigation.ShowQualityBadge(activity.IsActive, latest?.Severity);
        foreach (var footer in new[] { MonitorContent.Footer, RfContent.Footer })
        {
            footer.ShowQc(activity, latest != null, StudioLabels.Get, StudioLabels.Culture);
            footer.ShowQcResult(latest, StudioLabels.Get, StudioLabels.Culture);
        }
    }

    private void CancelActiveQc()
    {
        if (runningQc is not { IsCancellationRequested: false } active) return;
        active.Cancel();
        RefreshFooterQc();
    }

    private void QueueCameraQc(string path, QcCaptureLog? capture)
    {
        var entry = QcSessionHistoryEntry.ForPublishedRecording(path, capture);
        PublishBackground(entry);
        _ = CheckRecordingOnWorker(entry);
    }

    private Task CheckRecordingOnWorker(QcSessionHistoryEntry entry) =>
        recordedQc.EnqueueOnWorker(entry.FilePath, () => recordingQc.CheckAsync(entry));

    private void ObserveNewRecording(Task<TestSignalRecording> opening)
    {
        // Publication and QC finish on workers, including when the window closes during a clip.
        clipChecks.RemoveAll(work => work.Check.IsCompleted);
        var check = Task.Run(async () =>
        {
            TestSignalRecording handle;
            try { handle = await opening; }
            catch (Exception) { return; } // The start command presents the opening error.
            var entry = QcSessionHistoryEntry.ForRecording(Guid.NewGuid(), handle.Path, "RecordingActive", "", TelemetrySeverity.Info);
            recordingQc.Show(entry);
            TestSignalRecordedClip clip;
            try { clip = await handle.Completion; }
            catch (Exception ex)
            {
                var path = handle.PublishedPath ?? entry.FilePath;
                recordingQc.Show(entry with { FilePath = path, FileName = Path.GetFileName(path), TitleKey = "RecordingFailed",
                    Summary = ex.Message, Severity = TelemetrySeverity.Danger });
                return;
            }
            entry = QcSessionHistoryEntry.ForPublishedRecording(clip.Path, clip.Capture, entry);
            recordingQc.Show(entry);
            try
            {
                await CheckRecordingOnWorker(entry);
            }
            catch (Exception ex)
            {
                recordingQc.Show(entry.WithQcFailure(ex));
            }
        });
        clipChecks.Add((opening, check));
    }

    private void SelectWorkspace_Click(object sender, RoutedEventArgs e)
        => ShowWorkspace(sender == Navigation.Capture);

    private void ShowWorkspace(bool capture)
    {
        pageNavigation.Select(capture ? ActiveAppPage.Capture : ActiveAppPage.QcCenter);
        UpdateNavigation();
    }

    private Studio.StudioCapturePage? navigationOwner;

    private void UpdateNavigation()
    {
        StudioHeader.ShowPage(pageNavigation.Current);
        UpdateMonitorPresentation();
    }

    private void ArrangePages()
    {
        var page = pageNavigation.Current;
        var owner = rfSelected ? RfContent.CapturePage : MonitorContent.CapturePage;
        if (owner != navigationOwner)
        {
            navigationOwner?.Navigation = null;
            owner.Navigation = NavigationPages;
            navigationOwner = owner;
        }
        NavigationPages.Visibility = VisibleWhen(page != ActiveAppPage.Capture);
        Studio.StudioCapturePage.ShowPage(page, owner.Workbench, QcContent, SettingsPage);
        RefreshCaptureFooter();
    }

    private void RefreshCaptureFooter()
    {
        if (navigationOwner == null) return;
        bool active = (rfSelected ? RfContent.SessionActive : MonitorContent.SessionActive) || runningQc != null ||
            pendingMediaQc.Count != 0 || pendingRampQc.Count != 0;
        navigationOwner.CaptureFooter.Visibility = VisibleWhen(!fullscreen && pageNavigation.ShowsCaptureFooter(active));
    }

    private void SelectSource(string id)
    {
        if (!CanSwitchSource) return;
        var source = Sources.FirstOrDefault(s => s.Id == id);
        if (source == null) return;
        ApplySource(source);
        MonitorContent.RememberSource(source.Id);
    }

    private void ApplySource(StudioSource source)
    {
        if (source != selectedSource) displays?.CloseExternal();
        if (source != StudioSourceCatalog.DeckLink || !UnixDeckLinkAvailable)
            MonitorContent.SelectMediaInput(source == DesktopCamera || IsMediaInput(source) ? source : null);
        bool enteringDeckLink = source != selectedSource && source == StudioSourceCatalog.DeckLink && UnixDeckLinkAvailable;
        selectedSource = source;
        if (!enteringDeckLink) DeckLinkInspector.UpdateModeDetection();
        if (enteringDeckLink) _ = RefreshDeckLinkCatalog();
        ShowWorkspace(true);
        SyncScanControls();
        UpdateSourceHeader();
    }

    private void UpdateSourceHeader()
    {
        var header = StudioHeader;
        string Label(string key) => StudioLabels.Get(key);
        var selected = selectedSource;
        bool showDeckLink = UnixDeckLinkAvailable && selected == StudioSourceCatalog.DeckLink;
        DeckLinkCatalogInspector.Visibility = VisibleWhen(showDeckLink && !DeckLinkReady);
        SourceInfoInspector.Visibility = VisibleWhen(!showDeckLink);
        if (showDeckLink)
        {
            DeckLinkInspector.ApplyLanguage(Label, StudioLabels.Culture, true);
            RenderDeckLinkCatalog();
        }
        else if (!SourceHasMonitor)
        {
            bool planned = selected.Support == StudioSourceSupport.Planned;
            string status = planned ? "SourceStatusPlanned" : "StudioNativeSource";
            SourceInfoStage.Bind(selected, Label, status, planned ? WorkspaceCapabilities.PlannedAudio :
                selected == StudioSourceCatalog.DeckLink ? WorkspaceCapabilities.DeckLink : WorkspaceCapabilities.DecodedMedia,
                null, planned ? "PlannedBackendStageNotice" : "StudioNativeSourceHint", "StudioReturnTestSignal");
            SourceInfoInspector.Bind(selected, Label, status, planned ? "PlannedInspectorHint" : "StudioNativeSourceHint");
        }
        UpdateSourceIndicator();
        header.ConfigurationSummary.Text = Label(selected.Name);
        header.QuickSourceIcon.Glyph = selected.Icon;
        header.SourceRackHeading.Text = Label("SourceRackHeading");
        header.SourceRackLockNotice.Text = Label("SourceRackLockedNotice");
        header.SourceRackList.ItemsSource = Sources.Select(source =>
        {
            var active = source.Id == selected.Id;
            bool writing = active && (rfSelected ? RfContent.WritingClip : MonitorContent.WritingClip);
            var badge = writing ? "RecordingClock" : source.Support switch
            {
                StudioSourceSupport.Native when source == StudioSourceCatalog.DeckLink && UnixDeckLinkAvailable => null,
                StudioSourceSupport.Native when source == DesktopCamera => null,
                StudioSourceSupport.Native when IsMediaInput(source) => null,
                StudioSourceSupport.Native => "StudioNativeSource",
                StudioSourceSupport.Planned => "SourceStatusPlanned",
                _ => null
            };
            return header.SourceRow(source.Id, source.Icon, Label(source.Name), Label(source.Description),
                badge == null ? null : Label(badge), writing, active);
        }).ToArray();
        MonitorContent.ApplyLayoutLanguage();
        RfContent.ApplyLayoutLanguage();
        foreach (var workbench in new[] { MonitorContent.CaptureWorkbench, RfContent.CaptureWorkbench })
            workbench.InputHeading.Text = Label("Capture");
    }

    private void UpdateMonitorPresentation()
    {
        UpdateInspectorNotice();
        MonitorContent.SetSourceAvailable(SourceHasMonitor);
        bool rf = rfSelected;
        RfContent.UseReceiver(rf && RfContent.ReceiverKind > 0, rf && RfContent.ReceiverKind == 2);
        MonitorContent.Visibility = VisibleWhen(!rf);
        RfContent.Visibility = VisibleWhen(SourceHasMonitor && rf);
        ArrangePages();
        MonitorContent.SetPresented(!rf);
        RfContent.SetPresented(SourceHasMonitor && rf);
        UpdateSourceAvailability();
        UpdateSourceIndicator();
    }

    private void UpdateSourceIndicator() => StudioHeader.ShowSourceIndicator(
        rfSelected ? RfContent.SourceDot :
        selectedSource == StudioSourceCatalog.DeckLink && !DeckLinkReady ? "StudioTextMutedBrush" :
        SourceHasMonitor ? MonitorContent.SourceDot : "StudioInfoBrush");

    private bool CanSwitchSource => WorkspaceCommandState.CanSwitch(
        inputBusy: !(rfSelected ? RfContent.CanSwitchSource : MonitorContent.CanSwitchSource),
        foregroundQc: runningQc != null);
    private void UpdateSourceAvailability()
    {
        UpdateFileQcAvailability();
        StudioHeader.SetRackAvailability(CanSwitchSource);
        RefreshCaptureFooter();
    }

    private void ChangeInspector(InspectorAction action)
    {
        inspector.Change(ActualWidth, action);
        if (inspector.Pinned != MonitorContent.SpeakerPreferences.InspectorPinned)
            MonitorContent.SetInspectorPinned(inspector.Pinned);
        ArrangeInspector();
    }

    private void ArrangeInspector()
    {
        var layout = inspector.Arrange(ActualWidth, fullscreen);
        StudioHeader.SetInspectorOpen(layout.Open);
        MonitorContent.CaptureWorkbench.ArrangeInspector(layout);
        RfContent.CaptureWorkbench.ArrangeInspector(layout);
    }

    private void Shell_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Navigation.ShowBrand(e.NewSize.Width >= 620);
        ArrangeInspector();
    }

    internal bool NeedsDeferredClose => !foregroundWork.IsCompleted || MonitorContent.CameraNeedsClose || recordedQc.Count != 0 ||
        clipChecks.Any(work => !work.Check.IsCompleted);
    internal Task StopCameraForCloseAsync() => MonitorContent.StopCameraForCloseAsync();

    internal Task FinishCloseAsync()
    {
        if (closingChecks != null) return closingChecks;
        closing = true;
        displays?.CloseExternal();
        IsEnabled = false;
        DeckLinkInspector.UpdateModeDetection();
        RfContent.ClipChanged -= UpdateRfClip;
        MonitorContent.CameraRecordingPublished -= QueueCameraQc;
        MonitorContent.RecordingStarted -= ObserveNewRecording;
        MonitorContent.SourceAvailabilityChanged -= UpdateSourceAvailability;
        RfContent.SourceAvailabilityChanged -= UpdateSourceAvailability;
        MonitorContent.SourceSignalChanged -= UpdateSourceIndicator;
        RfContent.SourceSignalChanged -= UpdateSourceIndicator;
        MonitorContent.Options.Scan.Changed -= SyncScanControls;
        RfContent.Options.Scan.Changed -= SyncScanControls;
        RfContent.Close();
        runningQc?.Cancel();
        MonitorContent.Close();
        // An opening clip can publish after this snapshot. Its observer also awaits that clip's queued check.
        return closingChecks = Task.WhenAll(clipChecks.Select(work => work.Check).Append(recordedQc.Completion).Append(DrainForegroundAsync()));

        async Task DrainForegroundAsync()
        {
            try { await foregroundWork.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("Closing during QC: {0}", error); }
        }
    }

    private bool CanStartFileQc => !closing && runningQc is null &&
        (rfSelected ? RfContent.CanCheckFile : MonitorContent.CanCheckFile);

    private void UpdateFileQcAvailability() => Reports.CanCheckFile = CanStartFileQc && !fileRequestPending && !savingReport;

    private async Task RunFileRequestAsync(Func<Task> action)
    {
        if (!CanStartFileQc || fileRequestPending || savingReport) return;
        fileRequestPending = true;
        UpdateFileQcAvailability();
        try { await action(); }
        finally
        {
            fileRequestPending = false;
            UpdateFileQcAvailability();
        }
    }

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        if (SettingsPage.Visibility == Visibility.Visible) return;
        bool qc = QcContent.Visibility == Visibility.Visible && Reports.CanCheckFile;
        bool rf = pageNavigation.Current == ActiveAppPage.Capture && rfSelected && RfContent.CanOpenFile;
        var accept = (qc || rf) && e.DataView.Contains(StandardDataFormats.StorageItems);
        e.AcceptedOperation = accept ? DataPackageOperation.Copy : DataPackageOperation.None;
    }

    private async void Page_Drop(object sender, DragEventArgs e)
    {
        if (SettingsPage.Visibility == Visibility.Visible) return;
        if (pageNavigation.Current == ActiveAppPage.Capture && rfSelected && RfContent.CanOpenFile && e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            await RfContent.OpenDroppedAsync(e.DataView);
            return;
        }
        if (QcContent.Visibility != Visibility.Visible || runningQc is not null || !Reports.CanCheckFile ||
            !e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        await OpenQcFileAsync(async () =>
        {
            var items = await e.DataView.GetStorageItemsAsync();
            return items.OfType<StorageFile>().FirstOrDefault(item => OfflineFileQc.Identify(item.Path).HasValue);
        });
    }

    private Task OpenQcFileAsync(Func<Task<StorageFile?>> pick) => RunFileRequestAsync(async () =>
    {
        try
        {
            var file = await pick();
            if (file != null) await CheckFileAsync(file.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or Win32Exception or InvalidDataException or
            COMException or NotSupportedException or NotImplementedException)
        {
            ShowStatus(StudioLabels.Get("StudioQcCheckFailed"), ex.Message, InfoBarSeverity.Error);
        }
    });

    private async Task CheckFileAsync(string path)
    {
        if (!CanStartFileQc) return;
        if (OfflineFileQc.Identify(path) is null)
            throw new ArgumentException("Choose a .mov, .mp4, .mkv, .dv, .ts, .ts192, or .m2t file.");
        if (await ShowPendingRecordingAsync(Path.GetFullPath(path)) || !CanStartFileQc)
            return;
        var check = new OfflineFileQc(path);
        using var cancellation = new CancellationTokenSource();
        runningQc = cancellation;
        foregroundQcKey = StudioQcActivity.FileStage(check.Kind);
        RefreshFooterQc();
        var entryKind = QcSessionHistoryEntry.KindFor(check.Kind);
        Status.IsOpen = false;
        Reports.BeginRunning(path, entryKind);
        Reports.IsCancelVisible = true;
        QcStage? latest = null;

        var dispatcher = DispatcherQueue;
        void UpdateStage(QcStage stage)
        {
            void Render()
            {
                if (ReferenceEquals(runningQc, cancellation) && !cancellation.IsCancellationRequested)
                {
                    latest = stage;
                    foregroundQcKey = StudioQcActivity.FileStage(check.Kind, stage);
                    RefreshFooterQc();
                    Reports.UpdateMovStage(stage);
                }
            }

            if (dispatcher.HasThreadAccess)
                Render();
            else
                dispatcher.TryEnqueue(Render);
        }

        try
        {
            // A programmatic window close may drain this worker synchronously on the UI thread.
            var analysis = Task.Run(() => check.RunAsync(stageChanged: UpdateStage, cancellation: cancellation.Token));
            foregroundWork = analysis;
            var result = await analysis;
            if (closing) return;
            TrackResult(path, entryKind, result, latest);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or Win32Exception)
        {
            if (!closing) Display(QcSessionHistoryEntry.FromFailure(path, check.Kind, ex, null, latest, StudioLabels.Get, StudioLabels.Culture));
        }
        finally
        {
            foregroundWork = Task.CompletedTask;
            runningQc = null;
            if (!closing)
            {
                RefreshFooterQc();
                Reports.FinishRunning();
                Reports.IsCancelVisible = false;
            }
        }
    }

    private async Task<bool> ShowPendingRecordingAsync(string selectedPath)
    {
        var pending = QcRecordingPathMatch.Independent;
        foreach (var work in clipChecks.Where(work => !work.Check.IsCompleted && work.Opening.IsCompletedSuccessfully).ToArray())
        {
            var handle = work.Opening.Result;
            var clip = handle.Completion;
            if (clip.IsFaulted || clip.IsCanceled) continue;
            var saved = clip.IsCompletedSuccessfully ? clip.Result.Path : null;
            var match = await QcRecordingPaths.CompareAsync(selectedPath, handle.Path, saved);
            if (closing) return true;
            if (match == QcRecordingPathMatch.PublishedMedia)
            {
                var row = reports.Entries.FirstOrDefault(entry => entry.FilePath == saved);
                ShowStatus(StudioLabels.Get("StudioRecordedClip"), StudioLabels.Get(row?.TitleKey ?? "ClipQcQueued"));
                return true;
            }
            if (!work.Check.IsCompleted && match != QcRecordingPathMatch.Independent)
                pending = match;
        }
        var queued = await recordedQc.MatchReportPathAsync(selectedPath);
        if (closing) return true;
        if (queued == QcRecordingPathMatch.PublishedMedia)
        {
            ShowStatus(StudioLabels.Get("StudioRecordedClip"), StudioLabels.Get("QcChecking"));
            return true;
        }
        if (queued != QcRecordingPathMatch.Independent) pending = queued;
        if (pending == QcRecordingPathMatch.SharedReportNames)
            ShowStatus(StudioLabels.Get("StudioQcNameCollision"), StudioLabels.Get("StudioQcCollisionHint"));
        else if (pending == QcRecordingPathMatch.Unresolved)
            ShowStatus(StudioLabels.Get("StudioQcPathFailure"), StudioLabels.Get("StudioQcRetry"));
        return pending != QcRecordingPathMatch.Independent || closing;
    }

    private void ConfigureReports()
    {
        UpdateFileQcAvailability();
        Reports.RecoverMkvRequested += async (_, _) => await RunFileRequestAsync(RecoverAsync);
        Reports.CheckFileRequested += async (_, _) => await OpenQcFileAsync(() => DesktopFilePicker.PickAsync(OfflineFileQc.SupportedExtensions));
        Reports.CancelQcRequested += (_, _) => CancelActiveQc();
        Reports.FileDropped += async (_, path) => await RunFileRequestAsync(async () =>
        {
            try { await CheckFileAsync(path); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                InvalidOperationException or ArgumentException or Win32Exception)
            {
                Reports.ShowArtifactOpenError(ex.Message);
            }
        });
        Reports.OpenArtifactRequested += (_, artifact) => OpenArtifact(artifact);
        Reports.SaveTsReportRequested += async (_, report) => await SaveReportAsync(QcJsonExport.From(report));
        Reports.SaveDvReportRequested += async (_, report) => await SaveReportAsync(QcJsonExport.From(report));
        Reports.HistoryEntrySelected += (_, id) =>
        {
            if (reports.Find(id) is { } entry) Reports.RenderEntry(entry);
        };
        Reports.ClearHistoryRequested += (_, _) =>
        {
            reports.Clear();
            RefreshFooterQc();
            Reports.RenderHistory(reports.Entries, null);
            Reports.ClearDisplayedEntry();
        };
    }

    private void TrackResult(string path, QcEntryKind kind, OfflineQcResult result, QcStage? stage, Guid? id = null, QcCaptureLog? capture = null)
    {
        var entry = QcSessionHistoryEntry.FromResult(path, kind, result, capture, stage, StudioLabels.Get, StudioLabels.Culture);
        if (id.HasValue) entry = entry with { Id = id.Value };
        Display(entry);
    }

    private void Display(QcSessionHistoryEntry entry)
    {
        reports.Record(entry);
        RefreshFooterQc();
        Reports.RenderEntry(entry);
        Reports.RenderHistory(reports.Entries, entry.Id);
    }

    private async Task SaveReportAsync(QcJsonExport report)
    {
        if (savingReport) return;
        savingReport = true;
        UpdateFileQcAvailability();
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedFileName = report.SuggestedFileName
            };
            picker.FileTypeChoices.Add("JSON report", [".json"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
                return;
            await report.SaveAsync(file.Path, StudioLabels.Get("TsSaveDifferentFile"));
            Reports.ShowTsSaveStatus(StudioLabels.Get("TsJsonSaved"), file.Path, InfoBarSeverity.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or Win32Exception)
        {
            Reports.ShowTsSaveStatus(StudioLabels.Get("TsJsonSaveFailed"), ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            savingReport = false;
            UpdateFileQcAvailability();
        }
    }

    private async Task RecoverAsync()
    {
        if (!CanStartFileQc) return;
        try
        {
            var source = await DesktopFilePicker.PickAsync([".mkv"]);
            if (source is null || !CanStartFileQc) return;
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || !CanStartFileQc) return;
            var stem = Path.GetFileNameWithoutExtension(source.Path);
            if (stem.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)) stem = Path.GetFileNameWithoutExtension(stem);
            var target = Path.Combine(folder.Path, stem + "_recovered.mkv");
            using (var stop = new CancellationTokenSource())
            {
                runningQc = stop;
                foregroundQcKey = "MkvRecovering";
                RefreshFooterQc();
                Reports.IsCancelVisible = true;
                try
                {
                    foregroundWork = Task.Run(() => CaptureRack.Recording.LiveMatroskaRecovery.RecoverAsync(source.Path, target, stop.Token));
                    await foregroundWork;
                }
                finally
                {
                    foregroundWork = Task.CompletedTask;
                    runningQc = null;
                    if (!closing)
                    {
                        Reports.IsCancelVisible = false;
                        RefreshFooterQc();
                    }
                }
            }
            if (!closing) await CheckFileAsync(target);
        }
        catch (OperationCanceledException) { if (!closing) ShowStatus(StudioLabels.Get("QcCancelled"), ""); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or COMException or Win32Exception)
        {
            if (!closing) ShowStatus(StudioLabels.Get("MkvRecoverFailed"), ex.Message, InfoBarSeverity.Error);
        }
    }

    private void OpenArtifact(string artifact)
    {
        if (Reports.DisplayedEntry is not { } entry) return;
        Reports.ClearArtifactOpenError();
        var path = entry.ReportFiles.ResolveArtifact(artifact);
        if (path == null) return;
        try
        {
            var start = OperatingSystem.IsMacOS()
                ? new ProcessStartInfo("/usr/bin/open") { ArgumentList = { path } }
                : new ProcessStartInfo(path) { UseShellExecute = true };
            using var launched = Process.Start(start);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            Reports.ShowArtifactOpenError(ex.Message);
        }
    }

    private void ShowStatus(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        Status.IsOpen = true;
        Status.Title = title;
        Status.Message = message;
        Status.Severity = severity;
    }

    private static Visibility VisibleWhen(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
}
