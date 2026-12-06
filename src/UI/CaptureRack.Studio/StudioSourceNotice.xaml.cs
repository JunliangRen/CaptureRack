using CaptureRack.App;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioSourceNotice : UserControl
{
    private TelemetrySeverity severity;

    public StudioSourceNotice()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => RefreshTheme();
    }

    internal void Hide()
    {
        Visibility = Visibility.Collapsed;
        NoticeTitle.Text = NoticeMessage.Text = "";
        NoticeMessage.Visibility = Visibility.Collapsed;
    }

    internal void Show(string title, InfoBarSeverity level, string? detail) => Show(title, level switch
    {
        InfoBarSeverity.Error => TelemetrySeverity.Danger,
        InfoBarSeverity.Warning => TelemetrySeverity.Caution,
        InfoBarSeverity.Success => TelemetrySeverity.Normal,
        _ => TelemetrySeverity.Info
    }, detail);

    internal void Show(string title, TelemetrySeverity level, string? detail)
    {
        severity = level;
        NoticeTitle.Text = title;
        NoticeMessage.Text = detail ?? "";
        NoticeMessage.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        Visibility = Visibility.Visible;
        RefreshTheme();
    }

    internal void RefreshTheme()
    {
        if (Visibility != Visibility.Visible) return;
        var (soft, solid, glyph) = StudioNoticeStyle.For(severity);
        NoticeBanner.Background = StudioBrushes.Resolve(this, soft);
        NoticeIcon.Foreground = NoticeBanner.BorderBrush = StudioBrushes.Resolve(this, solid);
        NoticeIcon.Glyph = glyph;
    }
}
