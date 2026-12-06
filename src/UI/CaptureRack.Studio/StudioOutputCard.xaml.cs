using System.Globalization;
using CaptureRack.App;
using CaptureRack.Recording;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioOutputCard : UserControl
{
    private (string Value, bool Dark)? lastPresetStyle;

    public StudioOutputCard()
    {
        InitializeComponent();
        BitratePresetAutoBtn.Click += (_, _) => RecordingBitrateBox.Text = "";
        BitratePreset15Btn.Click += ApplyBitratePreset;
        BitratePreset25Btn.Click += ApplyBitratePreset;
        BitratePreset50Btn.Click += ApplyBitratePreset;
        EnableDeinterlaceQuickButton.Click += (_, _) =>
        {
            if (RecordingDeinterlaceBox.IsEnabled) RecordingDeinterlaceBox.IsChecked = true;
        };
    }

    private void ApplyBitratePreset(object sender, RoutedEventArgs e)
    {
        if (RecordingBitrateBox.IsEnabled && sender is Button { Tag: string value }) RecordingBitrateBox.Text = value;
    }

    internal void ApplyEncodingLanguage(Func<string, string> localize)
    {
        RecordingOutputPicker.ApplyLanguage(localize);
        VideoCodecLabel.Text = localize("EncodingVideoLabel");
        AudioCodecLabel.Text = localize("EncodingAudioLabel");
        AutomationProperties.SetName(VideoCodecPicker, VideoCodecLabel.Text);
        AutomationProperties.SetName(AudioCodecPicker, AudioCodecLabel.Text);
        RecordingOutputLabel.Text = localize("EncodingOutputLabel");
        RecordingBitrateLabel.Text = localize("EncodingBitrateLabel");
        RecordingLevelLabel.Text = localize("EncodingLevelLabel");
        AutomationProperties.SetName(RecordingOutputPicker, localize("EncodingOutputLabel"));
        AutomationProperties.SetName(RecordingBitrateBox, localize("EncodingBitrateLabel"));
        AutomationProperties.SetName(RecordingLevelBox, localize("EncodingLevelLabel"));
        RecordingDeinterlaceBox.Content = localize("EncodingDeinterlace");
        RecordingLevelBox.PlaceholderText = localize("EncodingAuto");
        RecordingBitrateErrorText.Text = localize("EncodingBadBitrate");
        RecordingInterlacedWarningText.Text = localize("EncodingInterlacedWarning");
        EnableDeinterlaceQuickButton.Content = localize("EncodingEnableDeinterlace");
    }

    internal void SetEncodingEditable(bool editable)
    {
        RecordingOutputPicker.IsEnabled = VideoCodecPicker.IsEnabled = AudioCodecPicker.IsEnabled =
            RecordingBitrateBox.IsEnabled = RecordingLevelBox.IsEnabled = RecordingDeinterlaceBox.IsEnabled =
            BitratePresetAutoBtn.IsEnabled = BitratePreset15Btn.IsEnabled = BitratePreset25Btn.IsEnabled =
            BitratePreset50Btn.IsEnabled = EnableDeinterlaceQuickButton.IsEnabled = editable;
    }

    internal bool ShowEncoding(bool available, RecordingEncodingControls controls, bool? interlaced,
        Func<string, string> localize, IFormatProvider culture)
    {
        RecordingEncodingPanel.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        VideoCodecPanel.Visibility = controls.ShowsVideoCodec ? Visibility.Visible : Visibility.Collapsed;
        AudioCodecPanel.Visibility = controls.ShowsAudioCodec ? Visibility.Visible : Visibility.Collapsed;
        AudioCodecPicker.ApplyAvailability(controls, controls.Channels, controls.SampleRateHz, localize);
        AudioCodecPicker.SelectedIndex = (int)controls.SelectedAudio;
        AudioCodecFallbackHint.Visibility = controls.ShowsAudioFallback ? Visibility.Visible : Visibility.Collapsed;
        if (controls.ShowsAudioFallback)
            AudioCodecFallbackHint.Text = string.Format(culture, localize("EncodingAudioFallbackPcm"), controls.Channels);

        bool parameters = controls.ShowsVideoParameters;
        RecordingEncoderParameters.Visibility = parameters ? Visibility.Visible : Visibility.Collapsed;
        if (parameters)
        {
            int kbps = RecordingEncoding.DefaultVideoKbps(controls.Output);
            var label = string.Format(culture, localize("EncodingPresetDefaultRate"), kbps / 1000);
            if (!Equals(BitratePresetAutoBtn.Content, label)) BitratePresetAutoBtn.Content = label;
            var placeholder = kbps.ToString(CultureInfo.InvariantCulture);
            if (RecordingBitrateBox.PlaceholderText != placeholder) RecordingBitrateBox.PlaceholderText = placeholder;
            UpdateBitratePresetVisuals();
        }
        bool badBitrate = parameters && !RecordingEncodingRules.ValidateBitrateText(RecordingBitrateBox.Text).IsValid;
        bool warn = parameters && RecordingEncodingRules.RequiresProgressiveDeinterlaceWarning(controls.Output,
            interlaced, RecordingDeinterlaceBox.IsChecked == true);
        RecordingBitrateErrorBanner.Visibility = badBitrate ? Visibility.Visible : Visibility.Collapsed;
        RecordingInterlacedBanner.Visibility = warn ? Visibility.Visible : Visibility.Collapsed;
        RecordingEncodingHint.Text = localize(controls.HintKey);
        return !badBitrate && !warn;
    }

    private void UpdateBitratePresetVisuals()
    {
        var text = RecordingBitrateBox.Text.Trim();
        var style = (text, StudioBrushes.IsDark(this));
        if (lastPresetStyle == style) return;
        lastPresetStyle = style;
        var activeBg = StudioBrushes.Resolve(this, "StudioAccentSoftBrush");
        var activeBorder = StudioBrushes.Resolve(this, "StudioAccentBrush");
        var idleBg = StudioBrushes.Transparent;
        var idleBorder = StudioBrushes.Resolve(this, "StudioHairlineBrush");
        var idleFg = StudioBrushes.Resolve(this, "StudioTextSecondaryBrush");

        void StylePreset(Button button, bool active)
        {
            button.Background = active ? activeBg : idleBg;
            button.BorderBrush = active ? activeBorder : idleBorder;
            button.BorderThickness = new Thickness(1);
            button.Foreground = active ? activeBorder : idleFg;
            button.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }

        StylePreset(BitratePresetAutoBtn, text.Length == 0);
        StylePreset(BitratePreset15Btn, text == "15000");
        StylePreset(BitratePreset25Btn, text == "25000");
        StylePreset(BitratePreset50Btn, text == "50000");
    }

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
