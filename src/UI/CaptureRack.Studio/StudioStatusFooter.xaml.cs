using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioStatusFooter : UserControl
{
    public StudioStatusFooter() => InitializeComponent();

    internal void SetDetails(string title, string message, string? path = null, bool showFileName = false)
    {
        SignalStatus.Title = title;
        SignalStatus.Message = message;
        StatusFileName.Text = Path.GetFileName(path) ?? "";
        StatusFileName.Visibility = path != null && showFileName ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(StatusFileName, path);
    }

    internal void SetSummary(string title, string? hint)
    {
        StatusTitleText.Text = title;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StatusDetailsButton, title);
        ToolTipService.SetToolTip(StatusDetailsButton, hint);
    }

    internal event RoutedEventHandler? OpenInspectorFromFooterRequested;
    private void OpenInspectorFromFooter_Click(object sender, RoutedEventArgs e) => OpenInspectorFromFooterRequested?.Invoke(sender, e);
    internal event RoutedEventHandler? QcModeButtonRequested;
    private void QcModeButton_Click(object sender, RoutedEventArgs e) => QcModeButtonRequested?.Invoke(sender, e);
    internal event RoutedEventHandler? CancelQcButtonRequested;
    private void CancelQcButton_Click(object sender, RoutedEventArgs e) => CancelQcButtonRequested?.Invoke(sender, e);
    internal event RoutedEventHandler? QcResultsButtonRequested;
    private void QcResultsButton_Click(object sender, RoutedEventArgs e) => QcResultsButtonRequested?.Invoke(sender, e);
}
