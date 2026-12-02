using System.Runtime.InteropServices;
using CaptureRack.App.Controls;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Globalization.NumberFormatting;

namespace CaptureRack.App.Views;

public sealed partial class RfInspectorView : UserControl
{
    private TextBlock SourceSectionHeading => SourceCard.SourceSectionHeading;
    private Button CopyDiagnosticsButton => SourceCard.CopyDiagnosticsButton;
    private FontIcon CopyDiagnosticsIcon => SourceCard.CopyDiagnosticsIcon;
    private Button RefreshButton => SourceCard.RefreshButton;
    private FontIcon RefreshIcon => SourceCard.RefreshIcon;
    private ProgressRing RefreshRing => SourceCard.RefreshRing;
    private TextBlock RefreshLabel => SourceCard.RefreshLabel;
    private TextBlock DeviceLabelText => SourceCard.DeviceLabelText;
    private ComboBox DeviceBox => SourceCard.DeviceBox;
    private Border PlaybackFilePanel => SourceCard.PlaybackFilePanel;
    private Studio.StudioRfFilePicker FilePicker => SourceCard.FilePicker;
    private StackPanel FileRatePanel => SourceCard.FileRatePanel;
    private TextBlock FileRateLabel => SourceCard.FileRateLabel;
    private NumberBox FileRate => SourceCard.FileRate;
    private Border DiagnosticsBanner => SourceCard.DiagnosticsBanner;
    private TextBlock Diagnostics => SourceCard.Diagnostics;
    private StackPanel FormatPanel => CaptureTuningCard.FormatPanel;
    private ComboBox Format => CaptureTuningCard.Format;
    private ComboBoxItem LdfFormat => CaptureTuningCard.LdfFormat;
    private StackPanel DddOptions => CaptureTuningCard.DddOptions;
    private ComboBox DddRate => CaptureTuningCard.DddRate;
    private ComboBox Sw401 => CaptureTuningCard.Sw401;
    private CheckBox TestRamp => CaptureTuningCard.TestRamp;
    private StackPanel RtlOptions => CaptureTuningCard.RtlOptions;
    private ComboBox RtlMode => CaptureTuningCard.RtlMode;
    private ComboBox FrequencyPreset => CaptureTuningCard.FrequencyPreset;
    private NumberBox Frequency => CaptureTuningCard.Frequency;
    private ComboBox RatePreset => CaptureTuningCard.RatePreset;
    private NumberBox CustomRate => CaptureTuningCard.CustomRate;
    private Border RtlErrorBanner => CaptureTuningCard.RtlErrorBanner;
    private TextBlock RtlSettingHint => CaptureTuningCard.RtlSettingHint;
    private global::CaptureRack.Studio.StudioVgaControl VgaControl => CaptureTuningCard.VgaControl;

    private Button RfOpenFile => FilePicker.Open;
    private FontIcon RfOpenFileIcon => FilePicker.Icon;
    private ProgressRing RfOpenFileSpinner => FilePicker.Busy;
    private TextBlock RfOpenFileLabel => FilePicker.Label;
    private TextBlock PlaybackFilePath => FilePicker.PathLabel;

    private sealed record SwitchChoice(string Label, string? Pattern);
    private sealed record RateChoice(string Label, int Hardware, int Output);

    private uint SelectedFrequency => Hertz(FrequencyPreset, Frequency);
    private int SelectedRate => (int)Hertz(RatePreset, CustomRate);

    private static uint Hertz(ComboBox menu, NumberBox custom) =>
        RtlTuning.Hertz(menu.SelectedItem as RtlPreset, custom.Value);

    private string? RtlSettingError => RtlTuning.ValidationError(SelectedFrequency, SelectedRate, RtlMode.SelectedIndex == 0);

    private bool? halfSupported;
    private bool initialized, refreshing, recording, restoring;
    private int vgaIndex = 8;
    private Slider Vga => VgaControl.Slider;
    private RfSettings savedSettings = new();
    private string? activeDeviceKey;
    private bool isFallbackDevice;
    private List<Func<string>> discoveryMessages = [];
    private Func<string, string> localize = key => key;

    internal RfPreviewOptionsBar PreviewOptions { get; } = new();
    internal event Action? OpenPlaybackRequested;
    internal event Action<string>? PlaybackFileDropped;
    internal event Action<string>? PlaybackFileDropFailed;
    public event Action? Changed;
    public event Action? SettingsPersistenceRequested;

    public bool IsPlayback => DeviceBox.SelectedItem is RfDeviceChoice { File: true };
    internal RfPlaybackFile? PlaybackFile { get; private set; }
    public string? DeviceLabel => (DeviceBox.SelectedItem as RfDeviceChoice)?.Label;
    public bool Ready => (!IsPlayback || PlaybackFile is not null) && !refreshing && DeviceBox.SelectedItem is RfDeviceChoice choice && (choice.Rtl is null || RtlSettingError is null);

    public bool HasOpenDropdown =>
        DeviceBox.IsDropDownOpen ||
        Format.IsDropDownOpen ||
        DddRate.IsDropDownOpen ||
        Sw401.IsDropDownOpen ||
        RtlMode.IsDropDownOpen ||
        FrequencyPreset.IsDropDownOpen ||
        RatePreset.IsDropDownOpen ||
        PreviewOptions.HasOpenDropdown;

    public RfInspectorView()
    {
        InitializeComponent();
        SourceCard.RefreshButton.Click += RefreshClick;
        SourceCard.CopyDiagnosticsButton.Click += CopyDiagnosticsClick;
        SourceCard.PlaybackFilePanel.Drop += PlaybackFilePanel_Drop;
        SourceCard.PlaybackFilePanel.DragOver += PlaybackFilePanel_DragOver;
        SourceCard.PlaybackFilePanel.DragLeave += PlaybackFilePanel_DragLeave;
        FileRate.Minimum = RfPlaybackFile.MinimumRateMsps;
        FileRate.Maximum = RfPlaybackFile.MaximumRateMsps;
        ((DecimalFormatter)FileRate.NumberFormatter).FractionDigits = 6;
        RfOpenFile.Click += (_, _) => OpenPlaybackRequested?.Invoke();
        FileRate.ValueChanged += (_, _) =>
        {
            if (restoring || PlaybackFile is not { } file) return;
            PlaybackFile = file.WithRateMsps(FileRate.Value);
            FileRate.Value = PlaybackFile.RateMsps;
            if (PlaybackFile == file) return;
            Update();
        };
        PreviewOptions.Changed += () =>
        {
            Update();
            NotifyPersist();
        };
        PreviewOptions.DisplayChanged += NotifyPersist;
        DeviceBox.SelectionChanged += (_, _) =>
        {
            if (restoring) return;
            if (DeviceBox.SelectedItem is RfDeviceChoice chosen)
            {
                activeDeviceKey = chosen.Key;
                isFallbackDevice = false;
            }
            Update();
            NotifyPersist();
        };
        Format.SelectionChanged += (_, _) =>
        {
            if (restoring) return;
            Changed?.Invoke();
            NotifyPersist();
        };
        RtlMode.SelectionChanged += (_, _) => UpdateRtlTuning(persist: true);
        TestRamp.Checked += (_, _) => { if (!restoring) { Changed?.Invoke(); NotifyPersist(); } };
        TestRamp.Unchecked += (_, _) => { if (!restoring) { Changed?.Invoke(); NotifyPersist(); } };
        DddRate.SelectionChanged += (_, _) =>
        {
            if (initialized && !restoring)
            {
                Update();
                NotifyPersist();
            }
        };
        Sw401.SelectionChanged += (_, _) =>
        {
            if (initialized && !restoring)
            {
                Changed?.Invoke();
                NotifyPersist();
            }
        };
        FrequencyPreset.SelectionChanged += (_, _) => UpdateRtlTuning(persist: true);
        RatePreset.SelectionChanged += (_, _) => UpdateRtlTuning(persist: true);
        Frequency.ValueChanged += (_, _) => UpdateRtlTuning(persist: true);
        CustomRate.ValueChanged += (_, _) => UpdateRtlTuning(persist: true);
        Vga.ValueChanged += (_, args) =>
        {
            var value = (int)Math.Round(args.NewValue);
            Volatile.Write(ref vgaIndex, value);
            if (!restoring)
                NotifyPersist();
        };
    }

    internal void RestoreSettings(RfSettings rf)
    {
        savedSettings = rf ?? new();
        restoring = true;
        try
        {
            activeDeviceKey = savedSettings.DeviceKey;
            Format.SelectedIndex = Math.Clamp(savedSettings.FormatIndex, 0, 2);
            TestRamp.IsChecked = savedSettings.TestRamp;
            RtlMode.SelectedIndex = Math.Clamp(savedSettings.RtlModeIndex, 0, 1);
            Frequency.Value = Math.Clamp(savedSettings.RtlFrequencyHz, 1u, uint.MaxValue);
            CustomRate.Value = Math.Clamp(savedSettings.RtlSampleRateHz, 1, 3_200_000);
            var vga = Math.Clamp(savedSettings.RtlVgaIndex, 0, 8);
            Volatile.Write(ref vgaIndex, vga);
            Vga.Value = vga;
            PreviewOptions.RestoreSettings(savedSettings);
            ApplyRestoredSelections();
        }
        finally
        {
            restoring = false;
        }
    }

    internal RfSettings ExportSettings()
    {
        if (!initialized)
            return savedSettings;

        var currentDeviceKey = isFallbackDevice
            ? savedSettings.DeviceKey
            : (DeviceBox.SelectedItem as RfDeviceChoice)?.Key ?? activeDeviceKey ?? savedSettings.DeviceKey;
        var freqCustom = FrequencyPreset.SelectedItem is RtlPreset { Hertz: 0 };
        var rateCustom = RatePreset.SelectedItem is RtlPreset { Hertz: 0 };
        var current = savedSettings with
        {
            DeviceKey = currentDeviceKey,
            FormatIndex = Format.SelectedIndex >= 0 ? Format.SelectedIndex : savedSettings.FormatIndex,
            DddRateMsps = (DddRate.SelectedItem as RateChoice)?.Output ?? savedSettings.DddRateMsps,
            Sw401 = (Sw401.SelectedItem as SwitchChoice)?.Pattern,
            TestRamp = TestRamp.IsChecked == true,
            RtlModeIndex = RtlMode.SelectedIndex >= 0 ? RtlMode.SelectedIndex : savedSettings.RtlModeIndex,
            RtlFrequencyHz = SelectedFrequency > 0 ? SelectedFrequency : savedSettings.RtlFrequencyHz,
            RtlCustomFrequency = freqCustom,
            RtlSampleRateHz = SelectedRate > 0 ? SelectedRate : savedSettings.RtlSampleRateHz,
            RtlCustomRate = rateCustom,
            RtlVgaIndex = Volatile.Read(ref vgaIndex)
        };
        current = PreviewOptions.WriteSettings(current);
        savedSettings = current;
        return current;
    }

    internal void UpdatePlaybackPicker(bool opening, bool canOpen)
    {
        RfOpenFileLabel.Text = localize(opening ? "RfOpeningFile" : "RfOpenFile");
        RfOpenFileIcon.Visibility = opening ? Visibility.Collapsed : Visibility.Visible;
        RfOpenFileSpinner.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        RfOpenFileSpinner.IsActive = opening;
        RfOpenFile.IsEnabled = canOpen;
    }

    internal void SetPlaybackFile(RfPlaybackFile file)
    {
        PlaybackFile = file;
        PlaybackFilePath.Text = file.Path;
        PlaybackFilePath.Visibility = Visibility.Visible;
        restoring = true;
        try
        {
            FileRate.Value = file.RateMsps;
        }
        finally
        {
            restoring = false;
        }
        Update();
        if (file.SupportsHifi) PreviewOptions.SelectHifiFile(file.IsHifiRecording, file.CenterFrequency);
    }

    public Func<int?> VgaReader()
    {
        bool supported = DeviceBox.SelectedItem is RfDeviceChoice { Vga: true };
        return () => supported ? Volatile.Read(ref vgaIndex) : null;
    }

    public RfRecording? Selection
    {
        get
        {
            if (DeviceBox.SelectedItem is not RfDeviceChoice { File: false } device) return null;
            var format = Format.SelectedIndex switch { 1 => RfFileFormat.Raw, 2 => RfFileFormat.Ldf, _ => RfFileFormat.Flac };
            if (device.Rtl is { } rtl)
                return RtlTuning.Recording(rtl, SelectedFrequency, SelectedRate, RtlMode.SelectedIndex == 0, format);
            var rate = DddRate.SelectedItem as RateChoice;
            return new(device.Ddd, null, rate?.Hardware == 20, SelectedFrequency, RtlMode.SelectedIndex == 0,
                format, TestRamp.IsChecked == true, (Sw401.SelectedItem as SwitchChoice)?.Pattern,
                rate is null ? 1 : rate.Hardware / rate.Output);
        }
    }

    public void Bind(Func<string, string> labels)
    {
        localize = labels;
        RenderDiscoveryMessages();
        restoring = true;
        try
        {
            SourceSectionHeading.Text = labels("RfSourceHeading");
            CaptureTuningCard.ApplyLanguage(labels);
            Telemetry.ApplyLanguage(labels);
            DeviceLabelText.Text = labels("Device");
            RefreshLabel.Text = refreshing ? labels("RfScanningDevices") : labels("Refresh");
            ToolTipService.SetToolTip(CopyDiagnosticsButton, labels("RfCopyDiagnostics"));
            AutomationProperties.SetName(CopyDiagnosticsButton, labels("RfCopyDiagnostics"));
            FileRateLabel.Text = $"{labels("RfMetricSampleRate")} (MSPS)";
            AutomationProperties.SetName(DeviceBox, labels("Device"));

            PreviewOptions.Bind(labels);

            var currentPattern = (Sw401.SelectedItem as SwitchChoice)?.Pattern ?? savedSettings.Sw401;
            var swItems = SwitchChoices(labels("RfSwitchUnknown")).ToArray();
            Sw401.ItemsSource = swItems;
            Sw401.SelectedItem = swItems.FirstOrDefault(s => s.Pattern == currentPattern) ?? swItems[0];

            BindRates((DeviceBox.SelectedItem as RfDeviceChoice)?.Ddd?.VendorId == 0x1209);

            var freqPresets = RtlTuning.Frequencies(labels("RtlCustom"));
            var ratePresets = RtlTuning.Rates(labels("RtlDefaultRateFormat"), labels("RtlCustom"));

            var prevFreqPreset = FrequencyPreset.SelectedItem as RtlPreset;
            var prevRatePreset = RatePreset.SelectedItem as RtlPreset;
            FrequencyPreset.ItemsSource = freqPresets;
            RatePreset.ItemsSource = ratePresets;

            if (prevFreqPreset is not null)
                FrequencyPreset.SelectedItem = freqPresets.FirstOrDefault(p => p.Hertz == prevFreqPreset.Hertz) ?? freqPresets[0];
            else
                SelectFrequencyFromSaved(freqPresets);

            if (prevRatePreset is not null)
                RatePreset.SelectedItem = ratePresets.FirstOrDefault(p => p.Hertz == prevRatePreset.Hertz) ?? ratePresets[1];
            else
                SelectRateFromSaved(ratePresets);

            // Re-label the Playback entry if devices were already populated.
            if (DeviceBox.ItemsSource is List<RfDeviceChoice> existing && existing.Count > 0)
            {
                var selectedIdx = DeviceBox.SelectedIndex;
                var updated = existing.Select(c => c.File ? c with { Label = labels("RfPlayback") } : c).ToList();
                DeviceBox.ItemsSource = updated;
                DeviceBox.SelectedIndex = Math.Clamp(selectedIdx, 0, updated.Count - 1);
            }
        }
        finally
        {
            restoring = false;
        }

        UpdateRtlTuning(persist: false);
        if (!initialized)
        {
            initialized = true;
            RefreshClick(this, new RoutedEventArgs());
        }
        else
        {
            Update();
        }
    }

    public void SetTelemetry(string text, double? fifoUsedPercent = null)
    {
        Telemetry.SetTelemetry(text, fifoUsedPercent);
        var hasText = !string.IsNullOrWhiteSpace(text);
        CopyDiagnosticsButton.Visibility = !string.IsNullOrWhiteSpace(Diagnostics.Text) || hasText
            ? Visibility.Visible : Visibility.Collapsed;
    }

    public void RefreshTheme()
    {
        Telemetry.RefreshTheme();
        RestorePlaybackPanelTheme();
    }

    public void SetRecording(bool active)
    {
        recording = active;
        Update();
    }

    private void ApplyRestoredSelections()
    {
        if (Sw401.ItemsSource is SwitchChoice[] swItems)
            Sw401.SelectedItem = swItems.FirstOrDefault(s => s.Pattern == savedSettings.Sw401) ?? swItems[0];
        if (DddRate.ItemsSource is RateChoice[] rateItems)
            DddRate.SelectedItem = rateItems.FirstOrDefault(r => r.Output == savedSettings.DddRateMsps) ?? rateItems[0];
        if (FrequencyPreset.ItemsSource is RtlPreset[] freqPresets)
            SelectFrequencyFromSaved(freqPresets);
        if (RatePreset.ItemsSource is RtlPreset[] ratePresets)
            SelectRateFromSaved(ratePresets);
    }

    private void SelectFrequencyFromSaved(RtlPreset[] presets)
    {
        if (savedSettings.RtlCustomFrequency)
        {
            FrequencyPreset.SelectedItem = presets[^1];
            Frequency.Value = Math.Clamp(savedSettings.RtlFrequencyHz, 1u, uint.MaxValue);
            return;
        }
        var match = presets.FirstOrDefault(p => p.Hertz == savedSettings.RtlFrequencyHz && p.Hertz > 0);
        if (match is not null)
        {
            FrequencyPreset.SelectedItem = match;
        }
        else if (savedSettings.RtlFrequencyHz > 0)
        {
            FrequencyPreset.SelectedItem = presets[^1];
            Frequency.Value = savedSettings.RtlFrequencyHz;
        }
        else
        {
            FrequencyPreset.SelectedIndex = 0;
        }
    }

    private void SelectRateFromSaved(RtlPreset[] presets)
    {
        if (savedSettings.RtlCustomRate)
        {
            RatePreset.SelectedItem = presets[^1];
            CustomRate.Value = Math.Clamp(savedSettings.RtlSampleRateHz, 1, 3_200_000);
            return;
        }
        var match = presets.FirstOrDefault(p => p.Hertz == (uint)Math.Max(0, savedSettings.RtlSampleRateHz) && p.Hertz > 0);
        if (match is not null)
        {
            RatePreset.SelectedItem = match;
        }
        else if (savedSettings.RtlSampleRateHz > 0)
        {
            RatePreset.SelectedItem = presets[^1];
            CustomRate.Value = savedSettings.RtlSampleRateHz;
        }
        else
        {
            RatePreset.SelectedItem = presets.FirstOrDefault(p => p.Hertz == RfRecording.DefaultRtlSampleRate) ?? presets[0];
        }
    }

    private void BindRates(bool protocolV1)
    {
        int selected = (DddRate.SelectedItem as RateChoice)?.Output ?? savedSettings.DddRateMsps;
        if (selected is not (40 or 20 or 10 or 5))
            selected = 40;
        var rates = new[] { 40, 20, 10, 5 }.Select(output =>
        {
            int hardware = DomesdayOptions.HardwareRateMsps(protocolV1, output);
            string mode = localize(hardware == output ? "RfHardwareRate" : "RfSoftwareRate");
            return new RateChoice($"{output} MSPS · {mode}", hardware, output);
        }).ToArray();
        halfSupported = protocolV1;
        DddRate.ItemsSource = rates;
        DddRate.SelectedItem = rates.Single(rate => rate.Output == selected);
    }

    private static IEnumerable<SwitchChoice> SwitchChoices(string unknown)
    {
        yield return new(unknown, null);
        foreach (var (pattern, gain) in DomesdayOptions.Switches())
            yield return new($"{pattern} · ×{gain:F2}", pattern);
    }

    private void UpdateRtlTuning(bool persist)
    {
        if (restoring) return;
        var customFreq = FrequencyPreset.SelectedItem is RtlPreset { Hertz: 0 };
        var customRate = RatePreset.SelectedItem is RtlPreset { Hertz: 0 };
        Frequency.Visibility = customFreq ? Visibility.Visible : Visibility.Collapsed;
        CustomRate.Visibility = customRate ? Visibility.Visible : Visibility.Collapsed;

        var error = RtlSettingError;
        RtlSettingHint.Text = error is null ? "" : localize(error);
        RtlErrorBanner.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        Changed?.Invoke();
        if (persist)
            NotifyPersist();
    }

    private void Update()
    {
        var choice = DeviceBox.SelectedItem as RfDeviceChoice;
        if (choice?.Ddd is null && Format.SelectedIndex == 2) Format.SelectedIndex = 0;
        LdfFormat.Visibility = choice?.Ddd is null ? Visibility.Collapsed : Visibility.Visible;
        LdfFormat.IsEnabled = choice?.Ddd is not null;
        bool edit = !recording && !refreshing;
        bool playback = IsPlayback;
#if REALTIME_RF
        bool hifi = playback && PlaybackFile?.SupportsHifi == true;
        bool canDecode = hifi || choice?.Ddd is not null || playback && PlaybackFile?.SupportsVideo == true;
#else
        bool hifi = false;
        bool canDecode = false;
#endif
        PreviewOptions.Update(canDecode, !refreshing, hifi, playback ? PlaybackFile?.Rate ?? 0 : Selection?.HardwareRate ?? 0);

        RefreshIcon.Visibility = refreshing ? Visibility.Collapsed : Visibility.Visible;
        RefreshRing.Visibility = refreshing ? Visibility.Visible : Visibility.Collapsed;
        RefreshRing.IsActive = refreshing;
        RefreshLabel.Text = localize(refreshing ? "RfScanningDevices" : "Refresh");

        DeviceBox.IsEnabled = Format.IsEnabled = RefreshButton.IsEnabled = RtlMode.IsEnabled =
            FrequencyPreset.IsEnabled = RatePreset.IsEnabled = Frequency.IsEnabled = CustomRate.IsEnabled = edit;
        RefreshButton.Visibility = playback ? Visibility.Collapsed : Visibility.Visible;
        PlaybackFilePanel.Visibility = playback ? Visibility.Visible : Visibility.Collapsed;
        FileRatePanel.Visibility = playback && PlaybackFile is not null ? Visibility.Visible : Visibility.Collapsed;
        FileRate.IsEnabled = edit;

        // Collapse capture/tuning controls cleanly during file playback instead of leaving disabled boxes.
        var showTuning = !playback && choice is not null;
        CaptureTuningCard.Visibility = showTuning ? Visibility.Visible : Visibility.Collapsed;
        FormatPanel.Visibility = playback ? Visibility.Collapsed : Visibility.Visible;
        Format.IsEnabled = edit && !playback;
        RtlOptions.Visibility = choice?.Rtl is null ? Visibility.Collapsed : Visibility.Visible;
        DddOptions.Visibility = choice?.Ddd is null ? Visibility.Collapsed : Visibility.Visible;
        Sw401.IsEnabled = TestRamp.IsEnabled = DddRate.IsEnabled = edit;
        bool supportsHalf = choice?.Ddd?.VendorId == 0x1209;
        if (halfSupported != supportsHalf) BindRates(supportsHalf);
        Vga.IsEnabled = choice?.Vga == true;
        CopyDiagnosticsButton.Visibility = !string.IsNullOrWhiteSpace(Diagnostics.Text) || !string.IsNullOrWhiteSpace(Telemetry.Reading)
            ? Visibility.Visible : Visibility.Collapsed;
        Changed?.Invoke();
    }

    private void NotifyPersist()
    {
        if (!restoring && initialized)
            SettingsPersistenceRequested?.Invoke();
    }

    private void PlaybackFilePanel_DragOver(object sender, DragEventArgs e)
    {
        var accept = IsPlayback && RfOpenFile.IsEnabled && e.DataView.Contains(StandardDataFormats.StorageItems);
        e.AcceptedOperation = accept ? DataPackageOperation.Copy : DataPackageOperation.None;
        if (accept)
        {
            PlaybackFilePanel.BorderBrush = StudioBrushes.Resolve(this, "StudioAccentBrush");
            PlaybackFilePanel.Background = StudioBrushes.Resolve(this, "StudioAccentSoftBrush");
        }
    }

    private void RestorePlaybackPanelTheme()
    {
        PlaybackFilePanel.BorderBrush = StudioBrushes.Resolve(this, "StudioHairlineBrush");
        PlaybackFilePanel.Background = StudioBrushes.Resolve(this, "StudioPanelSecondaryBrush");
    }

    private void PlaybackFilePanel_DragLeave(object sender, DragEventArgs e) =>
        RestorePlaybackPanelTheme();

    private async void PlaybackFilePanel_Drop(object sender, DragEventArgs e)
    {
        RestorePlaybackPanelTheme();
        if (!IsPlayback || !RfOpenFile.IsEnabled || !e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var rfFile = items.OfType<Windows.Storage.StorageFile>().FirstOrDefault(item =>
                RfPlaybackFile.Extensions.Contains(Path.GetExtension(item.Path), StringComparer.OrdinalIgnoreCase));
            if (rfFile is not null)
                PlaybackFileDropped?.Invoke(rfFile.Path);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException)
        {
            PlaybackFileDropFailed?.Invoke(ex.Message);
        }
    }

    private void CopyDiagnosticsClick(object sender, RoutedEventArgs args)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(DeviceLabel))
            lines.Add($"Source: {DeviceLabel}");
        if (!string.IsNullOrWhiteSpace(Diagnostics.Text))
            lines.Add(Diagnostics.Text);
        if (!string.IsNullOrWhiteSpace(Telemetry.Reading))
            lines.Add(Telemetry.Reading);
        if (lines.Count == 0)
            return;

        var package = new DataPackage();
        package.SetText(string.Join(Environment.NewLine, lines));
        Clipboard.SetContent(package);
        StudioFeedback.FlashCopied(CopyDiagnosticsIcon, "\uE8C8", themeRoot: this);
    }

    private async void RefreshClick(object sender, RoutedEventArgs args)
    {
        if (refreshing || recording) return;
        refreshing = true;
        var preferredKey = isFallbackDevice ? savedSettings.DeviceKey : (DeviceBox.SelectedItem as RfDeviceChoice)?.Key ?? activeDeviceKey;
        Update();
        var (choices, messages) = await Task.Run(() => RfDeviceCatalog.Discover(localize));

        restoring = true;
        try
        {
            DeviceBox.ItemsSource = choices;
            var targetIndex = RfDeviceSelectionHelper.ResolveSelectionIndex(
                choices.Select(c => c.Key).ToArray(),
                preferredKey,
                savedSettings.DeviceKey);
            DeviceBox.SelectedIndex = targetIndex;
            var chosen = targetIndex >= 0 && targetIndex < choices.Count ? choices[targetIndex] : null;
            isFallbackDevice = chosen is not null && !string.IsNullOrWhiteSpace(savedSettings.DeviceKey) &&
                !string.Equals(chosen.Key, savedSettings.DeviceKey, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(preferredKey, savedSettings.DeviceKey, StringComparison.OrdinalIgnoreCase);
            if (!isFallbackDevice && chosen is not null)
                activeDeviceKey = chosen.Key;
        }
        finally
        {
            restoring = false;
        }

        discoveryMessages = messages;
        RenderDiscoveryMessages();
        refreshing = false;
        Update();
    }

    private void RenderDiscoveryMessages()
    {
        Diagnostics.Text = string.Join(Environment.NewLine, discoveryMessages.Select(render => render()));
        DiagnosticsBanner.Visibility = discoveryMessages.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
