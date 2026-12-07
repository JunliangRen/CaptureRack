using CaptureRack.App.Controls;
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

    public StudioRfSourceCard()
    {
        InitializeComponent();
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

    internal void ShowScan(bool scanning, Func<string, string> label)
    {
        RefreshIcon.Visibility = scanning ? Visibility.Collapsed : Visibility.Visible;
        RefreshRing.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        RefreshRing.IsActive = scanning;
        RefreshLabel.Text = label(scanning ? "RfScanningDevices" : "Refresh");
    }

    internal void CopyDiagnostics(string? source, string telemetry)
    {
        var text = RfDeviceCatalog.DescribeDiagnostics(source, Diagnostics.Text, telemetry);
        if (text.Length == 0) return;
        var data = new DataPackage();
        data.SetText(text);
        Clipboard.SetContent(data);
        StudioFeedback.FlashCopied(CopyDiagnosticsIcon, "\uE8C8", themeRoot: this);
    }
}
