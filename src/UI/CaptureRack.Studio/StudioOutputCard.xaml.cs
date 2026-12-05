using CaptureRack.App;
using CaptureRack.Recording;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioOutputCard : UserControl
{
    public StudioOutputCard() => InitializeComponent();

    internal void ShowStorage(StudioStatusFooter footer, string folder, string? measuredFolder,
        RecordingCapacity? capacity, ulong totalBytes, Func<string, string> localize, IFormatProvider culture)
    {
        var display = RecordingStorageDisplay.ForFolder(folder, measuredFolder, capacity, totalBytes, localize, culture);
        InspectorStorageStatus.Text = display.Inspector;
        footer.StorageStatus.Text = display.Footer;
        InspectorStorageBar.Visibility = footer.FooterStorageBar.Visibility =
            display.Volume.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (display.Volume is { } usage)
        {
            InspectorStorageBar.Value = footer.FooterStorageBar.Value = usage.UsedPercent;
            InspectorStorageBar.Foreground = footer.FooterStorageBar.Foreground = StudioBrushes.Resolve(this, usage.Warning switch
            {
                SpaceWarning.Danger => "StudioDangerBrush",
                SpaceWarning.Caution => "StudioCautionBrush",
                _ => "StudioAccentBrush"
            });
        }
        ToolTipService.SetToolTip(footer.FooterStorageButton, display.ToolTip);
    }
}
