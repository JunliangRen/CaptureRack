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

    private Button RefreshButton => SourceCard.RefreshButton;
    private ComboBox DeviceBox => SourceCard.DeviceBox;
    private Studio.StudioRfFilePicker FilePicker => SourceCard.FilePicker;
    private NumberBox FileRate => SourceCard.FileRate;
    private string? RtlSettingError => CaptureTuningCard.Selection.RtlError;

    private bool? halfSupported;
    private bool initialized, refreshing, recording, restoring;
    private int vgaIndex = 8;
    private Slider Vga => CaptureTuningCard.VgaControl.Slider;
    private RfSettings savedSettings = new();
    private string? activeDeviceKey;
    private List<Func<string>> discoveryMessages = [];
    private Func<string, string> localize = key => key;

    internal Studio.StudioRfDecoderToolbar PreviewOptions { get; } = new();
    public event Action? Changed;
    public event Action? SettingsPersistenceRequested;

    public bool IsPlayback => SourceCard.SelectedKind == RfSourceKind.File;
    internal RfPlaybackFile? PlaybackFile { get; private set; }
    public string? DeviceLabel => SourceCard.SelectedDevice?.Label;
    public bool Ready => (!IsPlayback || PlaybackFile is not null) && !refreshing && SourceCard.SelectedDevice is { } choice && (choice.Rtl is null || RtlSettingError is null);

    public bool HasOpenDropdown =>
        DeviceBox.IsDropDownOpen ||
        CaptureTuningCard.HasOpenDropdown ||
        PreviewOptions.HasOpenDropdown;

    public RfInspectorView()
    {
        InitializeComponent();
        SourceCard.RefreshButton.Click += RefreshClick;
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
        SourceCard.DeviceChanged += chosen =>
        {
            if (restoring) return;
            if (chosen != null) activeDeviceKey = chosen.Key;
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

        var currentDeviceKey = SourceCard.DeviceKey ?? activeDeviceKey ?? savedSettings.DeviceKey;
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
        bool supported = SourceCard.SelectedDevice is { Vga: true };
        return () => supported ? Volatile.Read(ref vgaIndex) : null;
    }

    public RfRecording? Selection => CaptureTuningCard.Selection.Recording(SourceCard.SelectedDevice);

    public void Bind(Func<string, string> labels)
    {
        localize = labels;
        RfPanel.ShowDiscovery(discoveryMessages);
        restoring = true;
        try
        {
            SourceCard.ApplyLanguage(labels, refreshing);
            CaptureTuningCard.ApplyLanguage(labels);
            Telemetry.ApplyLanguage(labels);
            PreviewOptions.Bind(labels);

            bool protocolV1 = SourceCard.SelectedDevice?.Ddd?.VendorId == 0x1209;
            CaptureTuningCard.BindChoices(protocolV1, savedSettings, labels);
            halfSupported = protocolV1;

            SourceCard.RelabelPlayback(labels("RfPlayback"));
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

    public void SetTelemetry(string text, double? fifoUsedPercent = null) => RfPanel.SetTelemetry(text, fifoUsedPercent);

    public void RefreshTheme() => Telemetry.RefreshTheme();

    public void SetRecording(bool active)
    {
        recording = active;
        Update();
    }

    private void Update(RfPlaybackFile? openedFile = null)
    {
        var choice = SourceCard.SelectedDevice;
        var format = CaptureTuningCard.Format;
        var index = Studio.RfTuningSelection.AvailableFormat(format.SelectedIndex, choice?.Ddd != null);
        if (format.SelectedIndex != index) format.SelectedIndex = index;
        bool edit = !recording && !refreshing;
        bool playback = IsPlayback;
        var source = SourceCard.SelectedKind;
#if REALTIME_RF
        PreviewOptions.BindInput(source, PlaybackFile, Selection?.HardwareRate ?? 0, !refreshing, openedFile);
#else
        PreviewOptions.Update(false, !refreshing, false, 0);
#endif

        SourceCard.ShowScan(refreshing, localize);

        DeviceBox.IsEnabled = RefreshButton.IsEnabled = edit;
        RefreshButton.Visibility = playback ? Visibility.Collapsed : Visibility.Visible;
        RfPanel.ShowSource(new(source, PlaybackFile != null));
        FileRate.IsEnabled = edit;
        CaptureTuningCard.SetEditing(edit, choice?.Vga == true);
        bool supportsHalf = choice?.Ddd?.VendorId == 0x1209;
        if (halfSupported != supportsHalf)
        {
            halfSupported = supportsHalf;
            CaptureTuningCard.BindRates(supportsHalf, savedSettings, localize);
        }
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
        var preferredKey = SourceCard.DeviceKey ?? activeDeviceKey;
        Update();
        var (choices, messages) = await Task.Run(() => RfDeviceCatalog.Discover(localize));

        restoring = true;
        try
        {
            SourceCard.BindDevices(choices, preferredKey, savedSettings.DeviceKey);
            SourceCard.RelabelPlayback(localize("RfPlayback"));
            activeDeviceKey = SourceCard.DeviceKey ?? activeDeviceKey;
        }
        finally
        {
            restoring = false;
        }

        discoveryMessages = messages;
        RfPanel.ShowDiscovery(discoveryMessages);
        refreshing = false;
        Update();
    }
}
