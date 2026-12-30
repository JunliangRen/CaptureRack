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

    private bool updatingEncoding;
    internal event Action? EncodingChanged;
    internal RecordingAudioCodec PreferredAudio { get; private set; } = RecordingAudioCodec.Flac8;
    private RecordingOutput? SelectedVideoCodec => VideoCodecPicker.SelectedItem is ComboBoxItem { Tag: string tag } &&
        Enum.TryParse<RecordingOutput>(tag, out var codec) ? codec : null;
    internal RecordingEncoding SoftwarePreference { get; private set; } = new(RecordingOutput.Ffv1, AudioCodec: RecordingAudioCodec.Flac8);
    internal RecordingOutput SelectedOutput => RecordingOutputPicker.SelectedIndex == 1 ? SelectedVideoCodec ?? RecordingOutput.Native : RecordingOutput.Native;

    public StudioOutputCard()
    {
        InitializeComponent();
        RecordingOutputPicker.SelectionChanged += OnEncodingChanged;
        VideoCodecPicker.SelectionChanged += OnEncodingChanged;
        AudioCodecPicker.SelectionChanged += OnEncodingChanged;
        RecordingBitrateBox.TextChanged += OnEncodingChanged;
        RecordingLevelBox.TextChanged += OnEncodingChanged;
        RecordingDeinterlaceBox.Checked += OnEncodingChanged;
        RecordingDeinterlaceBox.Unchecked += OnEncodingChanged;
        BitratePresetAutoBtn.Click += (_, _) => RecordingBitrateBox.Text = "";
        BitratePreset15Btn.Click += ApplyBitratePreset;
        BitratePreset25Btn.Click += ApplyBitratePreset;
        BitratePreset50Btn.Click += ApplyBitratePreset;
        EnableDeinterlaceQuickButton.Click += (_, _) =>
        {
            if (RecordingDeinterlaceBox.IsEnabled) RecordingDeinterlaceBox.IsChecked = true;
        };
    }

    private void RememberSoftware()
    {
        SoftwarePreference = RecordingEncodingRules.RememberSoftware(SoftwarePreference,
            SelectedVideoCodec ?? RecordingOutput.Native, PreferredAudio, RecordingBitrateBox.Text,
            RecordingLevelBox.Text, RecordingDeinterlaceBox.IsChecked == true);
    }

    private void OnEncodingChanged(object sender, RoutedEventArgs args)
    {
        if (updatingEncoding) return;
        if (ReferenceEquals(sender, AudioCodecPicker) && AudioCodecPicker.SelectedItem is ComboBoxItem { Tag: string audio })
            PreferredAudio = Enum.Parse<RecordingAudioCodec>(audio);
        if (ReferenceEquals(sender, VideoCodecPicker))
        {
            updatingEncoding = true;
            try { RecordingLevelBox.Text = ""; }
            finally { updatingEncoding = false; }
        }
        RememberSoftware();
        EncodingChanged?.Invoke();
    }

    internal void RestoreEncoding(bool software, RecordingEncoding? encoding)
    {
        updatingEncoding = true;
        try
        {
            var output = encoding?.Output ?? RecordingOutput.Native;
            RecordingOutputPicker.SelectedIndex = software ? 1 : 0;
            VideoCodecPicker.SelectedItem = VideoCodecPicker.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => Equals(item.Tag, output.ToString())) ?? VideoCodecPicker.Items[0];
            PreferredAudio = RecordingEncodingRules.RestoreAudioPreference(output, encoding?.AudioCodec);
            RecordingBitrateBox.Text = encoding?.VideoKbps?.ToString(CultureInfo.InvariantCulture) ?? "";
            RecordingLevelBox.Text = encoding?.Level ?? "";
            RecordingDeinterlaceBox.IsChecked = encoding?.Deinterlace == true;
            RememberSoftware();
        }
        finally { updatingEncoding = false; }
    }

    internal (RecordingEncoding Encoding, bool BitrateValid) ReadEncoding(int channels, int rate, bool savePreference = false) =>
        RecordingEncodingRules.ReadSelection(SelectedOutput, PreferredAudio, channels, rate, RecordingBitrateBox.Text,
            RecordingLevelBox.Text, RecordingDeinterlaceBox.IsChecked == true, savePreference);

    private void ApplyBitratePreset(object sender, RoutedEventArgs e)
    {
        if (RecordingBitrateBox.IsEnabled && sender is Button { Tag: string value }) RecordingBitrateBox.Text = value;
    }

    internal void ApplyDestinationLanguage(Func<string, string> localize)
    {
        OutputHeading.Text = localize("Output");
        OutputHelpText.Text = localize("OutputHelp");
        AutomationProperties.SetName(OutputPath, localize("Folder"));
        OutputPath.PlaceholderText = localize("ChooseFolder");
        RecordingLabelHeading.Text = localize("RecordingLabelHeading");
        RecordingLabelBox.PlaceholderText = localize("RecordingLabelPlaceholder");
        BrowseLabel.Text = localize("Browse");
    }

    internal void SetDestinationEditable(bool editable)
    {
        OutputPath.IsEnabled = editable;
        RecordingLabelBox.IsEnabled = editable;
        BrowseButton.IsEnabled = editable;
    }

    internal void ApplyEncodingLanguage(Func<string, string> localize)
    {
        updatingEncoding = true;
        try
        {
            RecordingOutputPicker.ApplyLanguage(localize);
            int selected = RecordingOutputPicker.SelectedIndex;
            if (selected >= 0)
            {
                RecordingOutputPicker.SelectedIndex = -1;
                RecordingOutputPicker.SelectedIndex = selected;
            }
        }
        finally { updatingEncoding = false; }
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

    internal (bool InvalidBitrate, bool RequiresDeinterlace) ShowEncoding(bool available, RecordingEncodingControls controls, bool? interlaced,
        Func<string, string> localize, IFormatProvider culture)
    {
        RecordingEncodingPanel.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        VideoCodecPanel.Visibility = controls.ShowsVideoCodec ? Visibility.Visible : Visibility.Collapsed;
        AudioCodecPanel.Visibility = controls.ShowsAudioCodec ? Visibility.Visible : Visibility.Collapsed;
        updatingEncoding = true;
        try
        {
            AudioCodecPicker.ApplyAvailability(controls, controls.Channels, controls.SampleRateHz, localize);
            AudioCodecPicker.SelectedIndex = (int)controls.SelectedAudio;
        }
        finally { updatingEncoding = false; }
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
        return (badBitrate, warn);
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

    internal void ShowStorage(StudioStatusFooter footer, string folder, RecordingStorageReading reading,
        Func<ulong, RecordingCapacity> estimate, Func<string, string> localize, IFormatProvider culture)
    {
        var display = reading.Display(folder, estimate, localize, culture);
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
