using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CaptureRack.Audio;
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

internal sealed record RecordedClipEntry(Guid Id, string Path, string Status, QcResult? Report = null, UnoQcBanner? Banner = null, RfClipReport? RfReport = null)
{
    public string FileName => System.IO.Path.GetFileName(Path);
    public string ReportPath => Report?.CaptureLog ?? Path;
    public bool HasReport => Report != null || RfReport != null;
}

public sealed partial class MainPage : Page
{
    private CancellationTokenSource? runningQc;
    private QcResult? lastResult;
    private TsFileReport? lastTsReport;
    private DvFileReport? lastDvReport;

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

    private async void Settings_Opened(object sender, object e) => await RefreshSpeakerDevicesAsync();

    private void Settings_Closed(object sender, object e) => MonitorContent.SaveSpeakerPreferences();

    private async void RefreshDevices_Click(object sender, RoutedEventArgs e) => await RefreshSpeakerDevicesAsync();

    private async Task RefreshSpeakerDevicesAsync()
    {
        if (loadingDevices) return;
        loadingDevices = true;
        RefreshDevices.IsEnabled = SpeakerDevice.IsEnabled = false;
        DeviceListStatus.Text = "Looking for audio outputs…";
        IReadOnlyList<PlaybackDevice> devices = [];
        try
        {
            devices = await Task.Run(MonitorContent.SpeakerBackend.ListDevices);
            if (!closing) DeviceListStatus.Text = devices.Count == 0 ? "No audio outputs found." : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or NotSupportedException or COMException or Win32Exception or DllNotFoundException or
            EntryPointNotFoundException or BadImageFormatException)
        {
            if (!closing) DeviceListStatus.Text = $"Could not list audio outputs. {ex.Message}";
        }
        finally
        {
            if (!closing)
            {
                var profile = MonitorContent.SpeakerPreferences;
                var (choices, selected) = PlaybackDeviceChoices.Create(devices, profile.DeviceId, profile.DeviceName,
                    "System default", "{0} (unavailable)");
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
                    Publish(WithReport(entry, result, banner));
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
        var report = row.Report!;
        lastTsReport = null;
        lastDvReport = null;
        TsResults.Visibility = Visibility.Collapsed;
        TsSaveStatus.IsOpen = false;
        InputName.Text = row.FileName;
        InputPath.Text = row.Path;
        InputPath.Visibility = Visibility.Visible;
        ReportText.Text = "";
        ReportText.Visibility = Visibility.Collapsed;
        ViewLogButton.Content = "View QC log";
        var banner = row.Banner!;
        ShowMediaReport(report, banner.Warnings);
        ShowStatus(row.Status, report.CaptureLog, ToInfoBarSeverity(banner.Severity));
    }

    private void SelectWorkspace_Click(object sender, RoutedEventArgs e)
    {
        monitoring = sender == Navigation.Capture;
        UpdateNavigation();
        bool monitor = monitoring;
        QcActions.Visibility = QcContent.Visibility = VisibleWhen(!monitor);
        MonitorSource.Visibility = VisibleWhen(monitor);
        UpdateMonitorPresentation();
        if (monitor)
            SetDropHighlight(false);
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
        bool qc = QcContent.Visibility == Visibility.Visible && runningQc is null && OpenFileButton.IsEnabled;
        bool rf = RfContent.Visibility == Visibility.Visible && RfContent.CanOpenFile;
        var accept = (qc || rf) && e.DataView.Contains(StandardDataFormats.StorageItems);
        e.AcceptedOperation = accept ? DataPackageOperation.Copy : DataPackageOperation.None;
        SetDropHighlight(accept && qc);
    }

    private void Page_DragLeave(object sender, DragEventArgs e) => SetDropHighlight(false);

    private async void Page_Drop(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
        if (RfContent.Visibility == Visibility.Visible && RfContent.CanOpenFile && e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            await RfContent.OpenDroppedAsync(e.DataView);
            return;
        }
        if (QcContent.Visibility != Visibility.Visible || runningQc is not null || !OpenFileButton.IsEnabled ||
            !e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        OpenFileButton.IsEnabled = false;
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
            OpenFileButton.IsEnabled = true;
        }
    }

    private void SetDropHighlight(bool active)
    {
        if (active)
        {
            InputCard.BorderBrush = (Brush)Application.Current.Resources["UnoStudioAccentBrush"];
            InputCard.Background = (Brush)Application.Current.Resources["UnoStudioAccentSoftBrush"];
        }
        else
        {
            InputCard.BorderBrush = (Brush)Application.Current.Resources["UnoStudioHairlineBrush"];
            InputCard.Background = (Brush)Application.Current.Resources["UnoStudioCardBrush"];
        }
    }

    private async void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        OpenFileButton.IsEnabled = false;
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
            OpenFileButton.IsEnabled = true;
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
        lastResult = null;
        lastTsReport = null;
        lastDvReport = null;
        InputName.Text = Path.GetFileName(path);
        InputPath.Text = path;
        InputPath.Visibility = Visibility.Visible;
        MovResults.Visibility = Visibility.Collapsed;
        TsResults.Visibility = Visibility.Collapsed;
        TsSaveStatus.IsOpen = false;
        ReportText.Text = "";
        ReportText.Visibility = Visibility.Collapsed;
        ViewLogButton.Content = "View QC log";
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        CancelButton.IsEnabled = true;
        CancelButton.Visibility = Visibility.Visible;
        var checkingTitle = check.Kind switch
        {
            OfflineFileKind.Media => "Checking media",
            OfflineFileKind.Dv => "Checking DV stream",
            _ => "Checking transport stream"
        };
        ShowStatus(checkingTitle, "Starting offline QC.");

        var dispatcher = DispatcherQueue;
        void UpdateStage(QcStage stage)
        {
            void Render()
            {
                if (ReferenceEquals(runningQc, cancellation) && !cancellation.IsCancellationRequested)
                    ShowStatus(checkingTitle, QcReports.StageDescription(stage));
            }

            if (dispatcher.HasThreadAccess)
                Render();
            else
                dispatcher.TryEnqueue(Render);
        }

        try
        {
            var result = await check.RunAsync(stageChanged: UpdateStage, cancellation: cancellation.Token);
            var banner = UnoQcBanner.From(result);
            switch (result)
            {
                case OfflineQcResult.Media media:
                    ShowMediaReport(media.Report, banner.Warnings);
                    break;
                case OfflineQcResult.TransportStream stream:
                    ShowTsReport(stream.Report);
                    break;
                case OfflineQcResult.Dv dv:
                    ShowDvReport(dv.Report);
                    break;
            }
            ShowStatus(banner.Title, banner.Detail, ToInfoBarSeverity(banner.Severity));
        }
        finally
        {
            runningQc = null;
            ClipHistoryItems.IsEnabled = true;
            Progress.IsIndeterminate = false;
            Progress.Visibility = Visibility.Collapsed;
            CancelButton.Visibility = Visibility.Collapsed;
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

    private static InfoBarSeverity ToInfoBarSeverity(QcSeverity severity) => severity switch
    {
        QcSeverity.Success => InfoBarSeverity.Success,
        QcSeverity.Warning => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Error
    };

    private void ShowMediaReport(QcResult result, IReadOnlyList<string> warnings)
    {
        lastResult = result;
        Warnings.ItemsSource = warnings;
        Warnings.Visibility = VisibleWhen(warnings.Count > 0);
        LogName.Text = Path.GetFileName(result.CaptureLog);
        SetReportName(FrameMd5Name, result.FrameMd5);
        SetReportName(QctoolsName, result.QcToolsReport);
        MovResults.Visibility = Visibility.Visible;
    }

    private sealed record Metric(string Label, string Value);

    private void ShowTsReport(TsFileReport report)
    {
        lastTsReport = report;
        lastDvReport = null;
        StreamHeading.Text = "TRANSPORT STREAM DIAGNOSTICS";
        StreamDecodeNote.Text = "Audio/video decoding was not run for this TS check.";
        var stats = report.Analysis;
        TsFormat.Text = $"{report.Format.ToUpperInvariant()} · {stats.Packets:N0} packets · {stats.InputBytes:N0} bytes";
        Metric[] metrics =
        [
            new("Sync errors", $"{stats.SyncErrors:N0}"),
            new("Malformed packets", $"{stats.MalformedPackets:N0}"),
            new("Transport error indicator (TEI)", $"{stats.Tei:N0}"),
            new("Continuity errors", $"{stats.ContinuityErrors:N0}"),
            new("Trailing bytes", $"{stats.TrailingBytes:N0}"),
            new("PCR timestamps", $"{stats.PcrCount:N0}"),
            new("Backward PCR timestamps", $"{stats.PcrBackwards:N0}"),
            new("PTS timestamps", $"{stats.PtsCount:N0}")
        ];
        TsMetrics.ItemsSource = metrics;
        (string Label, long? Index)[] firstErrors =
        [
            ("Sync", stats.FirstSyncErrorPacket),
            ("Malformed", stats.FirstMalformedPacket),
            ("TEI", stats.FirstTeiPacket),
            ("Continuity", stats.FirstContinuityErrorPacket),
            ("Backward PCR", stats.FirstPcrBackwardsPacket)
        ];
        var positions = firstErrors.Where(error => error.Index.HasValue)
            .Select(error => $"{error.Label} · packet {error.Index:N0}").ToArray();
        TsFirstErrors.Text = $"First affected packets (zero-based)\n{string.Join("\n", positions)}";
        TsFirstErrorsCard.Visibility = VisibleWhen(positions.Length > 0);
        TsResults.Visibility = Visibility.Visible;
    }

    private void ShowDvReport(DvFileReport report)
    {
        lastDvReport = report;
        lastTsReport = null;
        StreamHeading.Text = "DV STREAM DIAGNOSTICS";
        var stats = report.Analysis;
        var format = stats.LastFrame is { } frame
            ? $"{frame.Encoding.DisplayName()} · {frame.Width} × {frame.Height} · {frame.FramesPerSecond:0.###} fps"
            : "DV";
        TsFormat.Text = $"{format} · {stats.InputBytes:N0} bytes";
        TsMetrics.ItemsSource = new Metric[]
        {
            new("Frames", $"{stats.Frames:N0}"),
            new("Invalid frames", $"{stats.InvalidFrames:N0}"),
            new("Trailing bytes", $"{stats.TrailingBytes:N0}"),
            new("Format changes", $"{stats.FormatChanges:N0}"),
            new("Timecode", $"{stats.FirstFrame?.Timecode ?? "—"} → {stats.LastFrame?.Timecode ?? "—"}"),
            new("Recording date", stats.FirstFrame?.RecordingDate ?? "—")
        };
        TsFirstErrorsCard.Visibility = Visibility.Collapsed;
        StreamDecodeNote.Text = report.Success
            ? "DV DIF structure check passed."
            : "Review the invalid frames or trailing bytes above.";
        TsResults.Visibility = Visibility.Visible;
    }

    private async void SaveTs_Click(object sender, RoutedEventArgs e)
    {
        string inputPath;
        string suffix;
        string json;
        if (lastTsReport is { } tsReport)
        {
            inputPath = tsReport.InputPath;
            suffix = ".ts-qc.json";
            json = tsReport.ToJson(indented: true);
        }
        else if (lastDvReport is { } dvReport)
        {
            inputPath = dvReport.InputPath;
            suffix = ".dv-qc.json";
            json = dvReport.ToJson();
        }
        else
        {
            return;
        }

        SaveTsButton.IsEnabled = false;
        OpenFileButton.IsEnabled = false;
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(inputPath) + suffix
            };
            picker.FileTypeChoices.Add("JSON report", [".json"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
                return;
            if (string.Equals(Path.GetFullPath(file.Path), inputPath, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a report filename different from the source file.");

            await FileIO.WriteTextAsync(file, json);
            ShowTsSaveStatus("JSON saved", file.Path, InfoBarSeverity.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or Win32Exception)
        {
            ShowTsSaveStatus("Could not save JSON", ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SaveTsButton.IsEnabled = true;
            OpenFileButton.IsEnabled = true;
        }
    }

    private void ShowTsSaveStatus(string title, string message, InfoBarSeverity severity)
    {
        TsSaveStatus.Title = title;
        TsSaveStatus.Message = message;
        TsSaveStatus.Severity = severity;
        TsSaveStatus.IsOpen = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        runningQc?.Cancel();
        CancelButton.IsEnabled = false;
        ShowStatus("Cancelling QC", "Stopping the current check.");
    }

    private async void ViewLog_Click(object sender, RoutedEventArgs e)
    {
        if (lastResult is not { } result)
            return;

        if (ReportText.Visibility == Visibility.Visible)
        {
            ReportText.Visibility = Visibility.Collapsed;
            ViewLogButton.Content = "View QC log";
            return;
        }

        ViewLogButton.IsEnabled = false;
        try
        {
            var text = await File.ReadAllTextAsync(result.CaptureLog);
            if (ReferenceEquals(lastResult, result))
            {
                ReportText.Text = text;
                ReportText.Visibility = Visibility.Visible;
                ViewLogButton.Content = "Hide QC log";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(lastResult, result))
                ShowStatus("Could not open QC log", ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            ViewLogButton.IsEnabled = true;
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (lastResult is not { } result)
            return;

        var folder = Path.GetDirectoryName(result.CaptureLog)!;
        try
        {
            var startInfo = OperatingSystem.IsMacOS()
                ? new ProcessStartInfo("/usr/bin/open") { ArgumentList = { folder } }
                : new ProcessStartInfo(folder) { UseShellExecute = true };
            using var process = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            ShowStatus("Could not open report folder", ex.Message, InfoBarSeverity.Error);
        }
    }

    private void ShowStatus(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        Status.Title = title;
        Status.Message = message;
        Status.Severity = severity;
    }

    private static void SetReportName(TextBlock label, string? path)
    {
        label.Text = Path.GetFileName(path) ?? "";
        label.Visibility = VisibleWhen(path is not null);
    }

    private static Visibility VisibleWhen(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
}
