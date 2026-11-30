using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
    private QcResult? lastResult;
    private TsFileReport? lastTsReport;
    private DvFileReport? lastDvReport;

    public MainPage() => InitializeComponent();

    private void SelectWorkspace_Click(object sender, RoutedEventArgs e)
    {
        bool monitor = sender == MonitorTab;
        MonitorTab.IsChecked = monitor;
        QcTab.IsChecked = !monitor;
        PageTitle.Text = monitor ? "CaptureRack" : "CaptureRack QC";
        PageSubtitle.Text = monitor ? "Signal monitoring" : "Offline Media Quality Control";
        QcActions.Visibility = QcContent.Visibility = VisibleWhen(!monitor);
        MonitorContent.Visibility = VisibleWhen(monitor);
        MonitorContent.SetPresented(monitor);
        if (monitor)
            SetDropHighlight(false);
    }

    private void Shell_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Brand.Visibility = VisibleWhen(e.NewSize.Width >= 620);

    internal void Close()
    {
        runningQc?.Cancel();
        MonitorContent.Close();
    }

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        var accept = QcContent.Visibility == Visibility.Visible && runningQc is null && OpenFileButton.IsEnabled &&
            e.DataView.Contains(StandardDataFormats.StorageItems);
        e.AcceptedOperation = accept ? DataPackageOperation.Copy : DataPackageOperation.None;
        SetDropHighlight(accept);
    }

    private void Page_DragLeave(object sender, DragEventArgs e) => SetDropHighlight(false);

    private async void Page_Drop(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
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
            var picker = new FileOpenPicker();
            // Linux portal globs are case-sensitive, and macOS has no UTI for extensions such as .ts192.
            // Both pickers show all files and let the shared case-insensitive check validate the selection.
            foreach (var extension in OperatingSystem.IsWindows() ? OfflineFileQc.SupportedExtensions : ["*"])
                picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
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
        if (OfflineFileQc.Identify(path) is null)
            throw new ArgumentException("Choose a .mov, .mp4, .mkv, .dv, .ts, .ts192, or .m2t file.");
        var check = new OfflineFileQc(path);
        using var cancellation = new CancellationTokenSource();
        runningQc = cancellation;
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
            ShowStatus(banner.Title, banner.Detail, banner.Severity switch
            {
                QcSeverity.Success => InfoBarSeverity.Success,
                QcSeverity.Warning => InfoBarSeverity.Warning,
                _ => InfoBarSeverity.Error
            });
        }
        finally
        {
            runningQc = null;
            Progress.IsIndeterminate = false;
            Progress.Visibility = Visibility.Collapsed;
            CancelButton.Visibility = Visibility.Collapsed;
        }
    }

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
