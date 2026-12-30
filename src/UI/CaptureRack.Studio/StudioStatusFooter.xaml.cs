using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioStatusFooter : UserControl
{
    public StudioStatusFooter() => InitializeComponent();

    internal static InfoBarSeverity PlaybackSeverity(RfPlaybackStatus status) => status.Severity switch
    {
        TelemetrySeverity.Danger => InfoBarSeverity.Error,
        TelemetrySeverity.Normal => InfoBarSeverity.Success,
        _ => InfoBarSeverity.Informational
    };

    internal void SetDetails(string title, string message, string? path = null, bool showFileName = false)
    {
        SignalStatus.Title = title;
        SignalStatus.Message = message;
        StatusFileName.Text = Path.GetFileName(path) ?? "";
        StatusFileName.Visibility = path != null && showFileName ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(StatusFileName, path);
    }

    internal string SignalBrushKey { get; private set; } = "StudioInfoBrush";

    internal void ShowSignalSummary(bool recording, bool noInput, string? hint, Func<string, string> label)
    {
        var summary = StudioFooterPresentation.Signal(recording, noInput);
        var severity = summary.WarnRecordingLoss ? InfoBarSeverity.Warning : SignalStatus.Severity;
        SignalBrushKey = severity switch
        {
            InfoBarSeverity.Error => "StudioDangerBrush",
            InfoBarSeverity.Warning => "StudioCautionBrush",
            InfoBarSeverity.Success => "StudioSignalLockBrush",
            _ => "StudioInfoBrush"
        };
        StatusDot.Fill = StudioBrushes.Resolve(this, SignalBrushKey);
        SetSummary(summary.TitleKey is { } key ? label(key) : SignalStatus.Title,
            summary.HintKey is { } detail ? label(detail) : hint);
    }

    private bool hasQcResult;
    private bool writingClip;
    private bool changingRecording;

    internal void SetRecordingState(bool writing, bool changing)
    {
        writingClip = writing;
        changingRecording = changing;
        RefreshResultButton();
    }

    internal void ShowQc(StudioQcActivity activity, bool hasResult, Func<string, string> label, IFormatProvider culture)
    {
        FooterQcStageText.Text = activity.Caption(label, culture);
        FooterQcActivePill.Visibility = activity.IsActive ? Visibility.Visible : Visibility.Collapsed;
        FooterQcActiveSpinner.IsActive = activity.IsActive;
        CancelQcButton.IsEnabled = activity.CanCancel;
        CancelQcButton.Visibility = activity.ForegroundKey is not null ? Visibility.Visible : Visibility.Collapsed;
        hasQcResult = hasResult;
        RefreshResultButton();
    }

    internal void ShowQcResult(QcSessionHistoryEntry? entry, Func<string, string> label, IFormatProvider culture)
    {
        QcResultsLabel.Text = entry?.ResultLabel(label, culture) ?? label("QcResults");
        if (entry is null) return;
        var (soft, solid, _) = entry.ResultStyle;
        var accent = StudioBrushes.Resolve(this, solid);
        QcResultsDot.Fill = accent;
        QcResultsButton.BorderBrush = accent;
        QcResultsButton.Background = StudioBrushes.Resolve(this, soft);
    }

    private void RefreshResultButton() =>
        QcResultsButton.Visibility = StudioFooterPresentation.ShowResult(FooterQcActiveSpinner.IsActive, hasQcResult, writingClip, changingRecording)
            ? Visibility.Visible : Visibility.Collapsed;

    private void SetSummary(string title, string? hint)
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
