using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace CaptureRack.Studio;

public sealed partial class StudioStatusFooter : UserControl
{
    public StudioStatusFooter() => InitializeComponent();

    internal event RoutedEventHandler? OpenInspectorFromFooterRequested;
    private void OpenInspectorFromFooter_Click(object sender, RoutedEventArgs e) => OpenInspectorFromFooterRequested?.Invoke(sender, e);
    internal event RoutedEventHandler? QcModeButtonRequested;
    private void QcModeButton_Click(object sender, RoutedEventArgs e) => QcModeButtonRequested?.Invoke(sender, e);
    internal event RoutedEventHandler? CancelQcButtonRequested;
    private void CancelQcButton_Click(object sender, RoutedEventArgs e) => CancelQcButtonRequested?.Invoke(sender, e);
    internal event RoutedEventHandler? QcResultsButtonRequested;
    private void QcResultsButton_Click(object sender, RoutedEventArgs e) => QcResultsButtonRequested?.Invoke(sender, e);
}
