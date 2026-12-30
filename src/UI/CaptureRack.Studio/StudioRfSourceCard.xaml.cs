using CaptureRack.App.Controls;
using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Globalization.NumberFormatting;

namespace CaptureRack.Studio;

public sealed partial class StudioRfSourceCard : UserControl
{
    private bool fileDragActive;
    private bool showingFileRate;
    private string? missingDeviceKey;

    internal bool BindingDevices { get; private set; }
    internal RfDeviceChoice? SelectedDevice => DeviceBox.SelectedItem as RfDeviceChoice;
    internal RfSourceKind SelectedKind => RfDeviceCatalog.SourceKind(SelectedDevice);
    internal string? DeviceKey => missingDeviceKey ?? SelectedDevice?.Key;
    internal event Action<RfDeviceChoice?>? DeviceChanged;

    public StudioRfSourceCard()
    {
        InitializeComponent();
        DeviceBox.SelectionChanged += (_, _) =>
        {
            if (BindingDevices) return;
            if (SelectedDevice != null) missingDeviceKey = null;
            DeviceChanged?.Invoke(SelectedDevice);
        };
        FileRate.Minimum = RfPlaybackFile.MinimumRateMsps;
        FileRate.Maximum = RfPlaybackFile.MaximumRateMsps;
        ((DecimalFormatter)FileRate.NumberFormatter).FractionDigits = 6;
        ActualThemeChanged += (_, _) => ShowFileDrag(fileDragActive);
    }

    internal void BindFileRate(Func<RfPlaybackFile?> editableFile, Action<RfPlaybackFile> apply)
    {
        FileRate.ValueChanged += (_, args) =>
        {
            if (showingFileRate || editableFile() is not { } file) return;
            var edited = file.WithRateMsps(args.NewValue);
            ShowFileRate(edited);
            if (edited != file) apply(edited);
        };
    }

    internal void ShowFileRate(RfPlaybackFile file)
    {
        showingFileRate = true;
        try { FileRate.Value = file.RateMsps; }
        finally { showingFileRate = false; }
    }

    internal void ShowFileDrag(bool active)
    {
        fileDragActive = active;
        PlaybackFilePanel.BorderBrush = CaptureRack.App.StudioBrushes.Resolve(this, active ? "StudioAccentBrush" : "StudioHairlineBrush");
        PlaybackFilePanel.Background = CaptureRack.App.StudioBrushes.Resolve(this, active ? "StudioAccentSoftBrush" : "StudioPanelSecondaryBrush");
    }

    internal void ApplyLanguage(Func<string, string> label, bool scanning)
    {
        SourceSectionHeading.Text = label("RfSourceHeading");
        DeviceLabelText.Text = label("Device");
        AutomationProperties.SetName(DeviceBox, DeviceLabelText.Text);
        var copy = label("RfCopyDiagnostics");
        AutomationProperties.SetName(CopyDiagnosticsButton, copy);
        ToolTipService.SetToolTip(CopyDiagnosticsButton, copy);
        FileRateLabel.Text = $"{label("RfMetricSampleRate")} (MSPS)";
        ShowScan(scanning, label);
    }

    internal void BindDevices(List<RfDeviceChoice> devices, string? preferred, string? saved)
    {
        var selection = RfDeviceCatalog.ResolveSelection(devices, preferred, saved);
        SetDevices(devices, selection.Index);
        missingDeviceKey = selection.MissingKey;
    }

    private void SetDevices(List<RfDeviceChoice> devices, int index)
    {
        BindingDevices = true;
        try
        {
            DeviceBox.ItemsSource = devices;
            DeviceBox.SelectedIndex = index;
        }
        finally { BindingDevices = false; }
    }

    internal void RelabelPlayback(string label)
    {
        if (DeviceBox.ItemsSource is not IReadOnlyList<RfDeviceChoice> items || items.Count == 0 ||
            items[^1] is not { File: true } playback || playback.Label == label) return;
        int index = DeviceBox.SelectedIndex;
        var updated = items.ToList();
        updated[^1] = playback with { Label = label };
        SetDevices(updated, index);
    }

    internal void ShowScan(bool scanning, Func<string, string> label)
    {
        RefreshIcon.Visibility = scanning ? Visibility.Collapsed : Visibility.Visible;
        RefreshRing.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        RefreshRing.IsActive = scanning;
        RefreshLabel.Text = label(scanning ? "RfScanningDevices" : "Refresh");
    }

    internal void ShowDiagnostics(IEnumerable<Func<string>> messages)
    {
        Diagnostics.Text = string.Join(Environment.NewLine, messages.Select(render => render()));
        DiagnosticsBanner.Visibility = string.IsNullOrWhiteSpace(Diagnostics.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void UpdateCopyCommand(string telemetry)
    {
        bool canCopy = RfDeviceCatalog.CanCopyDiagnostics(SelectedDevice, Diagnostics.Text, telemetry);
        var visibility = canCopy ? Visibility.Visible : Visibility.Collapsed;
        if (CopyDiagnosticsButton.Visibility != visibility) CopyDiagnosticsButton.Visibility = visibility;
    }

    internal void CopyDiagnostics(string telemetry)
    {
        var source = SelectedDevice;
        if (!RfDeviceCatalog.CanCopyDiagnostics(source, Diagnostics.Text, telemetry)) return;
        var text = RfDeviceCatalog.DescribeDiagnostics(source?.Label, Diagnostics.Text, telemetry);
        var data = new DataPackage();
        data.SetText(text);
        Clipboard.SetContent(data);
        StudioFeedback.FlashCopied(CopyDiagnosticsIcon, "\uE8C8", themeRoot: this);
    }
}
