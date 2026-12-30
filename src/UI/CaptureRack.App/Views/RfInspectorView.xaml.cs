using CaptureRack.Monitoring.Session;
using CaptureRack.App.Controls;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.App.Views;

public sealed partial class RfInspectorView : UserControl
{
    internal Studio.StudioRfSourceCard SourceCard => RfPanel.SourceCard;
    private Studio.StudioRfTuning CaptureTuningCard => RfPanel.CaptureTuningCard;
    private Studio.StudioRfTelemetry Telemetry => RfPanel.Telemetry;

    private Button CopyDiagnosticsButton => SourceCard.CopyDiagnosticsButton;
    private Button RefreshButton => SourceCard.RefreshButton;
    private ComboBox DeviceBox => SourceCard.DeviceBox;
    private Studio.StudioRfFilePicker FilePicker => SourceCard.FilePicker;
    private NumberBox FileRate => SourceCard.FileRate;
    private Border DiagnosticsBanner => SourceCard.DiagnosticsBanner;
    private TextBlock Diagnostics => SourceCard.Diagnostics;
    private string? RtlSettingError => CaptureTuningCard.Selection.RtlError;

    private bool? halfSupported;
    private bool initialized, refreshing, recording, restoring;
    private int vgaIndex = 8;
    private Slider Vga => CaptureTuningCard.VgaControl.Slider;
    private RfSettings savedSettings = new();
    private string? activeDeviceKey;
    private bool isFallbackDevice;
    private List<Func<string>> discoveryMessages = [];
    private Func<string, string> localize = key => key;

    internal Studio.StudioRfDecoderToolbar PreviewOptions { get; } = new();
    public event Action? Changed;
    public event Action? SettingsPersistenceRequested;

    public bool IsPlayback => DeviceBox.SelectedItem is RfDeviceChoice { File: true };
    internal RfPlaybackFile? PlaybackFile { get; private set; }
    public string? DeviceLabel => (DeviceBox.SelectedItem as RfDeviceChoice)?.Label;
    public bool Ready => (!IsPlayback || PlaybackFile is not null) && !refreshing && DeviceBox.SelectedItem is RfDeviceChoice choice && (choice.Rtl is null || RtlSettingError is null);

    public bool HasOpenDropdown =>
        DeviceBox.IsDropDownOpen ||
        CaptureTuningCard.HasOpenDropdown ||
        PreviewOptions.HasOpenDropdown;

    public RfInspectorView()
    {
        InitializeComponent();
        SourceCard.RefreshButton.Click += RefreshClick;
        SourceCard.CopyDiagnosticsButton.Click += (_, _) => SourceCard.CopyDiagnostics(DeviceLabel, Telemetry.Reading);
        SourceCard.BindFileRate(() => restoring ? null : PlaybackFile, edited =>
        {
            PlaybackFile = edited;
            Update();
        });
        PreviewOptions.Changed += () =>
        {
            Update();
            NotifyPersist();
        };
        PreviewOptions.DisplayChanged += _ => NotifyPersist();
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
        CaptureTuningCard.Edited += OnTuningEdited;
    }

    private void OnTuningEdited(Studio.RfTuningEdit edit)
    {
        if (edit == Studio.RfTuningEdit.Vga)
        {
            Volatile.Write(ref vgaIndex, (int)Math.Round(Vga.Value));
            NotifyPersist();
            return;
        }
        if (restoring || (!initialized && edit is Studio.RfTuningEdit.Rate or Studio.RfTuningEdit.Switches)) return;
        if (edit == Studio.RfTuningEdit.Rtl) CaptureTuningCard.ShowRtlFields(localize);
        if (edit == Studio.RfTuningEdit.Rate) Update();
        else Changed?.Invoke();
        NotifyPersist();
    }

    internal void RestoreSettings(RfSettings rf)
    {
        savedSettings = rf ?? new();
        restoring = true;
        try
        {
            activeDeviceKey = savedSettings.DeviceKey;
            CaptureTuningCard.RestoreSettings(savedSettings);
            Volatile.Write(ref vgaIndex, (int)Vga.Value);
            PreviewOptions.RestoreSettings(savedSettings);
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
        var current = CaptureTuningCard.WriteSettings(savedSettings, Volatile.Read(ref vgaIndex)) with { DeviceKey = currentDeviceKey };
        current = PreviewOptions.WriteSettings(current);
        savedSettings = current;
        return current;
    }

    internal void UpdatePlaybackPicker(bool opening, bool canOpen) =>
        FilePicker.ShowCommand(opening, canOpen, localize);

    internal void SetPlaybackFile(RfPlaybackFile file)
    {
        PlaybackFile = file;
        FilePicker.ShowFile(file.Path);
        SourceCard.ShowFileRate(file);
        Update(file);
    }

    public Func<int?> VgaReader()
    {
        bool supported = DeviceBox.SelectedItem is RfDeviceChoice { Vga: true };
        return () => supported ? Volatile.Read(ref vgaIndex) : null;
    }

    public RfRecording? Selection => CaptureTuningCard.Selection.Recording(DeviceBox.SelectedItem as RfDeviceChoice);

    public void Bind(Func<string, string> labels)
    {
        localize = labels;
        RenderDiscoveryMessages();
        restoring = true;
        try
        {
            SourceCard.ApplyLanguage(labels, refreshing);
            CaptureTuningCard.ApplyLanguage(labels);
            Telemetry.ApplyLanguage(labels);
            PreviewOptions.Bind(labels);

            bool protocolV1 = (DeviceBox.SelectedItem as RfDeviceChoice)?.Ddd?.VendorId == 0x1209;
            CaptureTuningCard.BindChoices(protocolV1, savedSettings, labels);
            halfSupported = protocolV1;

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

        CaptureTuningCard.ShowRtlFields(localize);
        Changed?.Invoke();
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

    public void RefreshTheme() => Telemetry.RefreshTheme();

    public void SetRecording(bool active)
    {
        recording = active;
        Update();
    }

    private void Update(RfPlaybackFile? openedFile = null)
    {
        var choice = DeviceBox.SelectedItem as RfDeviceChoice;
        var format = CaptureTuningCard.Format;
        var index = Studio.RfTuningSelection.AvailableFormat(format.SelectedIndex, choice?.Ddd != null);
        if (format.SelectedIndex != index) format.SelectedIndex = index;
        bool edit = !recording && !refreshing;
        bool playback = IsPlayback;
#if REALTIME_RF
        bool hifi = playback && PlaybackFile?.SupportsHifi == true;
        bool canDecode = hifi || choice?.Ddd is not null || playback && PlaybackFile?.SupportsVideo == true;
#else
        bool hifi = false;
        bool canDecode = false;
#endif
        PreviewOptions.Update(canDecode, !refreshing, hifi, playback ? PlaybackFile?.Rate ?? 0 : Selection?.HardwareRate ?? 0, openedFile);

        SourceCard.ShowScan(refreshing, localize);

        DeviceBox.IsEnabled = RefreshButton.IsEnabled = edit;
        RefreshButton.Visibility = playback ? Visibility.Collapsed : Visibility.Visible;
        var source = playback ? RfSourceKind.File : choice?.Rtl != null ? RfSourceKind.Rtl :
            choice?.Ddd != null ? RfSourceKind.Domesday : RfSourceKind.None;
        RfPanel.ShowSource(new(source, PlaybackFile != null));
        FileRate.IsEnabled = edit;
        CaptureTuningCard.SetEditing(edit, choice?.Vga == true);
        bool supportsHalf = choice?.Ddd?.VendorId == 0x1209;
        if (halfSupported != supportsHalf)
        {
            halfSupported = supportsHalf;
            CaptureTuningCard.BindRates(supportsHalf, savedSettings, localize);
        }
        CopyDiagnosticsButton.Visibility = !string.IsNullOrWhiteSpace(Diagnostics.Text) || !string.IsNullOrWhiteSpace(Telemetry.Reading)
            ? Visibility.Visible : Visibility.Collapsed;
        Changed?.Invoke();
    }

    private void NotifyPersist()
    {
        if (!restoring && initialized)
            SettingsPersistenceRequested?.Invoke();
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
