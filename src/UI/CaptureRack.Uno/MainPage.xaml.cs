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

internal sealed record RecordedClipEntry(Guid Id, string Path, string Status, QcResult? Report = null, UnoQcBanner? Banner = null, QcCaptureLog? Capture = null, RfClipReport? RfReport = null)
{
    public string FileName => System.IO.Path.GetFileName(Path);
    public string ReportPath => Report?.CaptureLog ?? Path;
    public bool HasReport => Report != null || RfReport != null;
}

public sealed partial class MainPage : Page
{
    private CancellationTokenSource? runningQc;
    private readonly QcSessionHistory reports = new();
    private bool savingReport;

    private readonly QcHistory<RecordedClipEntry> clipHistory = new(entry => entry.Id);
    private readonly List<(Task<TestSignalRecording> Opening, Task Check)> clipChecks = [];
    private readonly CancellationTokenSource clipQcCancellation = new();
    private readonly SemaphoreSlim clipQcSlot = new(1);
    private bool monitoring;
    private bool closing;
    private bool loadingDevices;

    public MainPage()
    {
        InitializeComponent();
        Navigation.Capture.Click += SelectWorkspace_Click;
        Navigation.QualityControl.Click += SelectWorkspace_Click;
        ApplyAppearance();
        ConfigureReports();
        UpdateNavigation();
        RfContent.ClipChanged += UpdateRfClip;
        MonitorContent.RecordingStarted += ObserveNewRecording;
        MonitorContent.SourceAvailabilityChanged += UpdateSourceAvailability;
        RfContent.SetListening = enabled =>
        {
            MonitorContent.SetListening(enabled);
            MonitorContent.SaveSpeakerPreferences();
        };
        RfContent.SpeakerSettings = () => MonitorContent.SpeakerPreferences;
        RfContent.SourceAvailabilityChanged += UpdateSourceAvailability;
    }

    internal void AttachWindow(Window window)
    {
        var appWindow = window.AppWindow;
        void RefreshPresenter()
        {
            bool full = appWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen;
            StudioHeader.Visibility = full ? Visibility.Collapsed : Visibility.Visible;
            RfContent.SetFullscreen(full);
        }
        RfContent.ToggleFullscreen = () => appWindow.SetPresenter(
            appWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen
                ? Microsoft.UI.Windowing.AppWindowPresenterKind.Default : Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
        appWindow.Changed += (_, args) => { if (args.DidPresenterChange) RefreshPresenter(); };
        var escape = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, args) =>
        {
            if (appWindow.Presenter.Kind != Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) return;
            RfContent.ToggleFullscreen();
            args.Handled = true;
        };
        KeyboardAccelerators.Add(escape);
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
            foreach (ComboBoxItem item in ThemeChoice.Items)
                item.Content = StudioLabels.Get("Theme" + item.Tag);
            ThemeChoice.SelectedItem = ThemeChoice.Items.Cast<ComboBoxItem>().FirstOrDefault(x => Equals(x.Tag, settings.Theme))
                ?? ThemeChoice.Items[1];
            LanguageChoice.SelectedItem = LanguageChoice.Items.Cast<ComboBoxItem>().First(x => Equals(x.Tag, language));
            ThemeChoice.Header = StudioLabels.Get("Theme");
            LanguageChoice.Header = StudioLabels.Get("Language");
            Navigation.SetLabels(StudioLabels.Get("CaptureModeTab"), StudioLabels.Get("QcCenterTab"));
            RefreshDevices.Content = StudioLabels.Get("Refresh");
            StudioSettingsButton.Content = StudioLabels.Get("Settings");
            SpeakerDevice.Header = StudioLabels.Get("AudioOutputLabel");
            var selected = Reports.DisplayedEntry?.Id;
            reports.TransformAll(entry => entry.Relocalize(StudioLabels.Get, StudioLabels.Culture));
            Reports.ApplyLanguage(StudioLabels.Get, StudioLabels.Culture);
            if (selected is Guid id && reports.Find(id) is { } entry) Reports.RenderEntry(entry);
            Reports.RenderHistory(reports.Entries, selected);
            MonitorContent.ApplyRecordingLanguage();
        }
        finally { applyingAppearance = false; }
    }

    private void Appearance_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (applyingAppearance || MonitorContent == null ||
            ThemeChoice.SelectedItem is not ComboBoxItem { Tag: string theme } ||
            LanguageChoice.SelectedItem is not ComboBoxItem { Tag: string language }) return;
        MonitorContent.SetAppearance(theme, language);
        ApplyAppearance();
    }

    private async void Settings_Opened(object sender, object e) => await RefreshSpeakerDevicesAsync();

    private void Settings_Closed(object sender, object e) => MonitorContent.SaveSpeakerPreferences();

    private async void RefreshDevices_Click(object sender, RoutedEventArgs e) => await RefreshSpeakerDevicesAsync();

    private async Task RefreshSpeakerDevicesAsync()
    {
        if (loadingDevices) return;
        loadingDevices = true;
        RefreshDevices.IsEnabled = SpeakerDevice.IsEnabled = false;
        DeviceListStatus.Text = StudioLabels.Get("StudioLoadingOutputs");
        IReadOnlyList<PlaybackDevice> devices = [];
        try
        {
            devices = await Task.Run(MonitorContent.SpeakerBackend.ListDevices);
            if (!closing) DeviceListStatus.Text = devices.Count == 0 ? StudioLabels.Get("StudioNoOutputs") : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or NotSupportedException or COMException or Win32Exception or DllNotFoundException or
            EntryPointNotFoundException or BadImageFormatException)
        {
            if (!closing) DeviceListStatus.Text = string.Format(StudioLabels.Culture, StudioLabels.Get("StudioOutputListError"), ex.Message);
        }
        finally
        {
            if (!closing)
            {
                var profile = MonitorContent.SpeakerPreferences;
                var (choices, selected) = PlaybackDeviceChoices.Create(devices, profile.DeviceId, profile.DeviceName,
                    StudioLabels.Get("AudioOutputDefault"), StudioLabels.Get("AudioOutputUnavailable"));
                SpeakerDevice.ItemsSource = choices;
                SpeakerDevice.SelectedItem = selected;
                RefreshDevices.IsEnabled = SpeakerDevice.IsEnabled = true;
            }
            loadingDevices = false;
        }
    }

    private void SpeakerDevice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loadingDevices && SpeakerDevice.SelectedItem is PlaybackDevice endpoint)
            MonitorContent.SetSpeakerDevice(endpoint);
    }

    private void UpdateRfClip(RfClipEntry entry) =>
        UpdateClip(new(entry.Id, entry.Path, entry.Error is null || entry.Report is null ? entry.Status :
            $"{entry.Status} · {entry.Report.Summary}", RfReport: entry.Report));

    private void UpdateClip(RecordedClipEntry row)
    {
        clipHistory.Record(row);
        if (row.Report is { } result)
        {
            var selected = Reports.DisplayedEntry?.Id;
            var entry = QcSessionHistoryEntry.FromResult(row.Path, QcEntryKind.Mov, new OfflineQcResult.Media(result),
                row.Capture, null, StudioLabels.Get, StudioLabels.Culture) with { Id = row.Id };
            reports.Record(entry);
            if (runningQc == null && (selected is null || selected == entry.Id)) Reports.RenderEntry(entry);
            Reports.RenderHistory(reports.Entries, Reports.DisplayedEntry?.Id);
        }
        ClipHistoryPanel.Visibility = Visibility.Visible;
        ClipHistoryItems.ItemsSource = clipHistory.Entries.ToArray();
    }

    private void ObserveNewRecording(Task<TestSignalRecording> opening)
    {
        var dispatcher = DispatcherQueue;
        void Publish(RecordedClipEntry row) => dispatcher.TryEnqueue(() =>
        {
            if (!closing) UpdateClip(row);
        });

        // Publication and QC finish on workers, including when the window closes during a clip.
        clipChecks.RemoveAll(work => work.Check.IsCompleted);
        var check = Task.Run(async () =>
        {
            TestSignalRecording handle;
            try { handle = await opening; }
            catch (Exception) { return; } // The start command presents the opening error.
            var entry = new RecordedClipEntry(Guid.NewGuid(), handle.Path, "Recording");
            Publish(entry);
            try
            {
                var clip = await handle.Completion;
                entry = entry with { Path = clip.Path };
                Publish(entry with { Status = clip.Capture.CaptureError ?? "Queued for QC" });
                await clipQcSlot.WaitAsync();
                try
                {
                    Publish(entry with { Status = "Checking recording" });
                    var result = await clip.RunQcAsync(clipQcCancellation.Token);
                    var banner = UnoQcBanner.From(new OfflineQcResult.Media(result), clip.Capture);
                    Publish(WithReport(entry with { Capture = clip.Capture }, result, banner));
                }
                finally { clipQcSlot.Release(); }
            }
            catch (Exception ex)
            {
                Publish(entry with { Path = handle.PublishedPath ?? entry.Path, Status = ex.Message });
            }
        });
        clipChecks.Add((opening, check));
    }

    private static RecordedClipEntry WithReport(RecordedClipEntry entry, QcResult result, UnoQcBanner banner)
    {
        var title = banner.Severity == QcSeverity.Warning && result.Status == QcStatus.Passed
            ? "QC passed with warnings" : banner.Title;
        return entry with { Status = $"{title} · {result.Summary}", Report = result, Banner = banner };
    }

    private async void ViewClipReport_Click(object sender, RoutedEventArgs e)
    {
        if (runningQc is null && sender is FrameworkElement { DataContext: RecordedClipEntry { Report: not null } row })
            ShowClipReport(row);
        else if (runningQc is null && sender is FrameworkElement { XamlRoot: { } root, DataContext: RecordedClipEntry { RfReport: { } report } rf })
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root, Title = rf.FileName, CloseButtonText = "Close",
                Content = new ScrollViewer
                {
                    MaxHeight = Math.Max(120, root.Size.Height * 0.6),
                    Content = new TextBlock { Text = report.Details, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
                }
            };
            await dialog.ShowAsync();
        }
    }

    private void ShowClipReport(RecordedClipEntry row)
    {
        if (reports.Find(row.Id) is { } existing)
        {
            Reports.RenderEntry(existing);
            Reports.RenderHistory(reports.Entries, existing.Id);
        }
        else TrackResult(row.Path, QcEntryKind.Mov, new OfflineQcResult.Media(row.Report!), null, row.Id, row.Capture);
    }

    private void SelectWorkspace_Click(object sender, RoutedEventArgs e)
    {
        monitoring = sender == Navigation.Capture;
        UpdateNavigation();
        bool monitor = monitoring;
        QcContent.Visibility = VisibleWhen(!monitor);
        MonitorSource.Visibility = VisibleWhen(monitor);
        UpdateMonitorPresentation();
    }

    private void UpdateNavigation()
    {
        Navigation.SetActive(monitoring, !monitoring);
    }

    private void MonitorSource_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (MonitorContent != null && RfContent != null)
            UpdateMonitorPresentation();
    }

    private void UpdateMonitorPresentation()
    {
        bool monitor = monitoring;
        bool rf = MonitorSource.SelectedIndex >= 1;
        RfContent.UseReceiver(MonitorSource.SelectedIndex >= 2, MonitorSource.SelectedIndex == 3);
        MonitorContent.Visibility = VisibleWhen(monitor && !rf);
        RfContent.Visibility = VisibleWhen(monitor && rf);
        MonitorContent.SetPresented(monitor && !rf);
        RfContent.SetPresented(monitor && rf);
        UpdateSourceAvailability();
    }

    private void UpdateSourceAvailability() => MonitorSource.IsEnabled = MonitorSource.SelectedIndex >= 1
        ? RfContent.CanSwitchSource : MonitorContent.CanSwitchSource;

    private void Shell_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Navigation.ShowBrand(e.NewSize.Width >= 620);

    internal void Close()
    {
        closing = true;
        RfContent.ClipChanged -= UpdateRfClip;
        MonitorContent.RecordingStarted -= ObserveNewRecording;
        MonitorContent.SourceAvailabilityChanged -= UpdateSourceAvailability;
        RfContent.SourceAvailabilityChanged -= UpdateSourceAvailability;
        RfContent.Close();
        runningQc?.Cancel();
        clipQcCancellation.Cancel();
        MonitorContent.Close();
        // QC writes a terminal report even for a cancelled check. It never awaits the UI dispatcher.
        Task.WhenAll(clipChecks.Select(work => work.Check)).GetAwaiter().GetResult();
        clipQcCancellation.Dispose();
        clipQcSlot.Dispose();
    }

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        bool qc = QcContent.Visibility == Visibility.Visible && Reports.CanCheckFile;
        bool rf = RfContent.Visibility == Visibility.Visible && RfContent.CanOpenFile;
        var accept = (qc || rf) && e.DataView.Contains(StandardDataFormats.StorageItems);
        e.AcceptedOperation = accept ? DataPackageOperation.Copy : DataPackageOperation.None;
    }

    private async void Page_Drop(object sender, DragEventArgs e)
    {

        if (RfContent.Visibility == Visibility.Visible && RfContent.CanOpenFile && e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            await RfContent.OpenDroppedAsync(e.DataView);
            return;
        }
        if (QcContent.Visibility != Visibility.Visible || runningQc is not null || !Reports.CanCheckFile ||
            !e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        Reports.CanCheckFile = false;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var file = items.OfType<StorageFile>().FirstOrDefault(item =>
                OfflineFileQc.Identify(item.Path).HasValue);
            if (file is not null)
                await CheckFileAsync(file.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or Win32Exception or InvalidDataException or
            COMException or NotSupportedException or NotImplementedException)
        {
            ShowStatus("Could not check file", ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            Reports.CanCheckFile = true;
        }
    }

    private async Task OpenFileAsync()
    {
        Reports.CanCheckFile = false;
        try
        {
            var file = await DesktopFilePicker.PickAsync(OfflineFileQc.SupportedExtensions);
            if (file is not null)
                await CheckFileAsync(file.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or Win32Exception or InvalidDataException or
            COMException or NotSupportedException or NotImplementedException)
        {
            ShowStatus("Could not check file", ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            Reports.CanCheckFile = true;
        }
    }

    private async Task CheckFileAsync(string path)
    {
        var kind = OfflineFileQc.Identify(path);
        if (kind is null)
            throw new ArgumentException("Choose a .mov, .mp4, .mkv, .dv, .ts, .ts192, or .m2t file.");
        if (kind == OfflineFileKind.Media && await ShowPendingRecordingAsync(Path.GetFullPath(path)))
            return;
        var check = new OfflineFileQc(path);
        using var cancellation = new CancellationTokenSource();
        runningQc = cancellation;
        ClipHistoryItems.IsEnabled = false;
        var entryKind = check.Kind switch
        {
            OfflineFileKind.Media => QcEntryKind.Mov,
            OfflineFileKind.Dv => QcEntryKind.Dv,
            _ => QcEntryKind.TransportStream
        };
        Status.IsOpen = false;
        Reports.BeginRunning(path, entryKind);
        Reports.IsCancelVisible = Reports.IsCancelEnabled = true;
        QcStage? latest = null;

        var dispatcher = DispatcherQueue;
        void UpdateStage(QcStage stage)
        {
            void Render()
            {
                if (ReferenceEquals(runningQc, cancellation) && !cancellation.IsCancellationRequested)
                {
                    latest = stage;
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
            var result = await check.RunAsync(stageChanged: UpdateStage, cancellation: cancellation.Token);
            TrackResult(path, entryKind, result, latest);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or Win32Exception)
        {
            Display(new(Guid.NewGuid(), path, Path.GetFileName(path), entryKind, DateTimeOffset.UtcNow,
                QcOutcome.FailureTitle(check.Kind), ex.Message, TelemetrySeverity.Danger, [], LastStage: latest));
        }
        finally
        {
            runningQc = null;
            ClipHistoryItems.IsEnabled = true;
            Reports.FinishRunning();
            Reports.IsCancelVisible = false;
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
                var row = clipHistory.Entries.FirstOrDefault(entry => entry.Path == saved);
                ShowStatus("Recorded clip", row?.Status ?? "Queued for QC");
                return true;
            }
            if (!work.Check.IsCompleted && match != QcRecordingPathMatch.Independent)
                pending = match;
        }
        if (pending == QcRecordingPathMatch.SharedReportNames)
            ShowStatus("QC report names in use", "A recording with this filename stem uses the same capture log and FrameMD5 names. Open this file again after recording QC finishes.");
        else if (pending == QcRecordingPathMatch.Unresolved)
            ShowStatus("Could not compare recording paths", "Open this file again after recording QC finishes.");
        return pending != QcRecordingPathMatch.Independent || closing;
    }

    private void ConfigureReports()
    {
        Reports.CanCheckFile = true;
        Reports.RecoverMkvRequested += async (_, _) => await RecoverAsync();
        Reports.CheckFileRequested += async (_, _) => await OpenFileAsync();
        Reports.CancelQcRequested += (_, _) => { runningQc?.Cancel(); Reports.IsCancelEnabled = false; };
        Reports.FileDropped += async (_, path) =>
        {
            if (!Reports.CanCheckFile || runningQc != null) return;
            Reports.CanCheckFile = false;
            try { await CheckFileAsync(path); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                InvalidOperationException or ArgumentException or Win32Exception)
            {
                Reports.ShowArtifactOpenError(ex.Message);
            }
            finally { Reports.CanCheckFile = true; }
        };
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
        Reports.RenderEntry(entry);
        Reports.RenderHistory(reports.Entries, entry.Id);
    }

    private async Task SaveReportAsync(QcJsonExport report)
    {
        if (savingReport) return;
        savingReport = true;
        Reports.CanCheckFile = false;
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
            Reports.CanCheckFile = true;
        }
    }

    private async Task RecoverAsync()
    {
        if (closing || !Reports.CanCheckFile) return;
        Reports.CanCheckFile = false;
        try
        {
            var source = await DesktopFilePicker.PickAsync([".mkv"]);
            if (source is null || closing) return;
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || closing) return;
            var stem = Path.GetFileNameWithoutExtension(source.Path);
            if (stem.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)) stem = Path.GetFileNameWithoutExtension(stem);
            var target = Path.Combine(folder.Path, stem + "_recovered.mkv");
            using (var stop = new CancellationTokenSource())
            {
                runningQc = stop;
                Reports.IsCancelVisible = Reports.IsCancelEnabled = true;
                try { await Task.Run(() => CaptureRack.Recording.LiveMatroskaRecovery.RecoverAsync(source.Path, target, stop.Token)); }
                finally { runningQc = null; }
            }
            runningQc = null;
            if (!closing) await CheckFileAsync(target);
        }
        catch (OperationCanceledException) { ShowStatus(StudioLabels.Get("QcCancelled"), ""); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or COMException or Win32Exception)
        {
            ShowStatus(StudioLabels.Get("MkvRecoverFailed"), ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            runningQc = null;
            Reports.IsCancelVisible = false;
            Reports.CanCheckFile = true;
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
