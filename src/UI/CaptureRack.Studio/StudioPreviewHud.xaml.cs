using CaptureRack.App;
using CaptureRack.DeckLink;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioPreviewHud : UserControl
{
    public StudioPreviewHud() => InitializeComponent();

    internal void ShowTape(string? summary)
    {
        var visibility = summary == null ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        var text = summary ?? "";
        if (PreviewTapeDetail.Text != text) PreviewTapeDetail.Text = text;
        if (PreviewTapeDetail.Visibility != visibility) PreviewTapeDetail.Visibility = visibility;
    }

    internal void ShowAudio(CaptureRack.Core.CaptureAudioInfo? audio, Func<string, string> label, IFormatProvider culture)
    {
        PreviewAudioDetail.Visibility = audio == null ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        PreviewAudioDetail.Text = audio == null ? "" : CaptureRack.Monitoring.Session.StudioAudioCaption.Format(audio, label, culture);
    }

    internal void Show(bool noInput, int width, int height, string format, PreviewScanMode scan, long frames,
        Func<string, string> label, IFormatProvider culture, string? error)
    {
        var scanLabel = label(scan switch
        {
            PreviewScanMode.Progressive => "DsProgressive",
            PreviewScanMode.TopFirst => "PreviewTopFirst",
            PreviewScanMode.BottomFirst => "PreviewBottomFirst",
            PreviewScanMode.ProgressiveSegmented => "PreviewPsf",
            _ => "DsFieldUnknown"
        });
        var text = string.Format(culture, label("PreviewFrameDetail"), label(noInput ? "PreviewNoInputFrame" : "PreviewLiveFrame"),
            width, height, format, scanLabel, frames);
        PreviewDetail.Text = error == null ? text : $"{text} · BWDIF: {error}";
        PreviewHudDot.Fill = StudioBrushes.Resolve(this, noInput ? "StudioCautionBrush" : "StudioSignalLockBrush");
    }
}
