using CaptureRack.Audio;
using CaptureRack.Monitoring.Session;
using System.Globalization;
using CaptureRack.DeckLink;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace CaptureRack.App.Views;

public sealed record DeckLinkModeOption(string Label, uint? Id);

public sealed partial class DeckLinkInspectorView : UserControl
{
    private Func<string, string> localize = key => key;
    private CultureInfo culture = CultureInfo.InvariantCulture;
    private bool syncing;
    private bool canEditInput = true;
    private bool vancScanActive;
    private TelemetrySeverity vancScanSeverity = TelemetrySeverity.Normal;
    private bool showFilledVancLines;

    public CapturePixelFormat SelectedVideoFormat { get; private set; } = CapturePixelFormat.V210;
    public CaptureAudioFormat SelectedAudioFormat { get; private set; } = CaptureAudioFormat.Pcm16;
    public uint SelectedAudioChannels { get; private set; } = CaptureAudio.Channels;

    public string AnalogNtscIre { get; private set; } = "Driver";
    public string AnalogComponentLevel { get; private set; } = "Driver";
    public string AnalogAudioLevel { get; private set; } = "Driver";
    public bool AnalogAudioGainOverride { get; private set; }
    public double AnalogAudioGainLeftDb { get; private set; }
    public double AnalogAudioGainRightDb { get; private set; }
    public bool AnalogAudioGainLinked { get; private set; } = true;
    public VancInputOptions VancInput { get; private set; } = new();
    public bool CanMapVancInput => SelectedDevice?.SupportsVancInputMapping == true &&
        SelectedVideoSource is { } source && DeckLinkCapture.IsVancScanInput(source.Id);

    public CaptureDevice? SelectedDevice => DevicePicker.SelectedItem as CaptureDevice;
    public VideoInputSource? SelectedVideoSource => VideoInputPicker.SelectedItem as VideoInputSource;
    public AudioInputSource? SelectedAudioSource => AudioInputPicker.SelectedItem as AudioInputSource;
    public DeckLinkModeOption? SelectedMode => ModePicker.SelectedItem as DeckLinkModeOption;

    internal InspectorFeedback GetNotice(DeckLinkSettings? saved, string? error, bool capturing)
    {
        bool missing = (SelectedVideoSource is null && saved?.VideoSource != null) ||
            (SelectedAudioSource is null && saved?.AudioSource != null) || (SelectedMode is null && saved?.ModeSelected == true);
        return InspectorFeedback.DeckLink(error, SelectedDevice != null,
            saved?.DeviceName, missing, capturing, localize, culture);
    }

    public bool HasOpenDropdown =>
        DevicePicker.IsDropDownOpen || VideoInputPicker.IsDropDownOpen ||
        AudioInputPicker.IsDropDownOpen || ModePicker.IsDropDownOpen ||
        AnalogIrePicker.IsDropDownOpen || AnalogComponentPicker.IsDropDownOpen ||
        AnalogAudioLevelPicker.IsDropDownOpen;

    public bool HasCompleteSelection =>
        SelectedDevice is not null && SelectedVideoSource is not null &&
        SelectedAudioSource is not null && SelectedMode is not null;

    internal (CaptureDevice Device, uint? Mode, CaptureRouting Routing, AnalogInputOptions Analog,
        CapturePixelFormat Pixel, CaptureAudioFormat Audio, uint Channels) ReadCaptureSelection() =>
        (SelectedDevice!, SelectedMode!.Id, new CaptureRouting(SelectedVideoSource!.Id, SelectedAudioSource!.Id)
        {
            VancInput = CanMapVancInput ? VancInput : null
        }, BuildAnalogInputOptions(), SelectedVideoFormat, SelectedAudioFormat, SelectedAudioChannels);

    public bool SupportsVancScan { get; set; } = true;
    public event EventHandler? RefreshDevicesRequested;
    public event EventHandler? SelectionChanged;
    public event EventHandler? VideoFormatChanged;
    public event EventHandler? AudioFormatChanged;
    public event EventHandler? AudioChannelsChanged;
    public event EventHandler? AnalogSettingsChanged;
    public event EventHandler? VancSettingsChanged;
    public event EventHandler? VancScanRequested;

    public DeckLinkInspectorView()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => RefreshTheme();
        Loaded += (_, _) => RefreshTheme();
    }

    internal void BindEdits(Action restartPreview, Action selectionChanged, Action formatChanged, Action settingsChanged)
    {
        var edits = new Studio.DeckLinkInspectorEdits(() => ShowVancScanStatus("", scanning: false),
            restartPreview, selectionChanged, formatChanged, settingsChanged);
        SelectionChanged += (_, _) => edits.SelectInput();
        VideoFormatChanged += (_, _) => edits.ChangeVideoFormat();
        AudioFormatChanged += (_, _) => edits.ChangeAudioFormat();
        AudioChannelsChanged += (_, _) => edits.ChangeAudioFormat();
        AnalogSettingsChanged += (_, _) => edits.ChangeInputSettings();
        VancSettingsChanged += (_, _) => edits.ChangeInputSettings();
    }

    internal DeckLinkSettings ExportSettings(DeckLinkSettings deckLink)
    {
        if (SelectedDevice is { } device)
        {
            var sameDevice = deckLink.DeviceId is { } id ? device.PersistentId == id : deckLink.DeviceName == device.Name;
            var video = SelectedVideoSource;
            var audio = SelectedAudioSource;
            var mode = SelectedMode;
            var keepMode = sameDevice && (video is null || video.Id == deckLink.VideoSource) && deckLink.ModeSelected;
            deckLink = deckLink with
            {
                DeviceId = device.PersistentId,
                DeviceName = device.Name,
                VideoSource = video?.Id ?? (sameDevice ? deckLink.VideoSource : null),
                AudioSource = audio?.Id ?? (sameDevice ? deckLink.AudioSource : null),
                ModeSelected = mode is not null || keepMode,
                ModeId = mode is not null ? mode.Id : keepMode ? deckLink.ModeId : null
            };
        }

        return deckLink with
        {
            VideoFormat = (uint)SelectedVideoFormat,
            AudioFormat = (uint)SelectedAudioFormat,
            AudioChannels = SelectedAudioChannels,
            AnalogNtscIre = AnalogNtscIre,
            AnalogComponentLevel = AnalogComponentLevel,
            AnalogAudioLevel = AnalogAudioLevel,
            AnalogAudioGainOverride = AnalogAudioGainOverride,
            AnalogAudioGainLeftDb = AnalogAudioGainLeftDb,
            AnalogAudioGainRightDb = AnalogAudioGainRightDb,
            AnalogAudioGainLinked = AnalogAudioGainLinked,
            VancInput = VancInput
        };
    }

    public AnalogInputOptions BuildAnalogInputOptions() =>
        AnalogInputOptionsBuilder.Build(
            AnalogNtscIre,
            AnalogComponentLevel,
            AnalogAudioLevel,
            AnalogAudioGainOverride,
            AnalogAudioGainLeftDb,
            AnalogAudioGainRightDb);

    public void RestoreAnalogSettings(
        string ntscIre, string componentLevel, string audioLevel,
        bool gainOverride, double leftDb, double rightDb, bool linked)
    {
        AnalogNtscIre = ntscIre;
        AnalogComponentLevel = componentLevel;
        AnalogAudioLevel = audioLevel;
        AnalogAudioGainOverride = gainOverride;
        AnalogAudioGainLeftDb = Math.Clamp(leftDb, -12, 12);
        AnalogAudioGainRightDb = Math.Clamp(rightDb, -12, 12);
        AnalogAudioGainLinked = linked;
        SyncAnalogUiFromState();
    }

    public void FillVancInputLines(VancInputOptions filled)
    {
        var changed = VancInput != filled;
        showFilledVancLines = true;
        RestoreVancSettings(filled);
        if (changed)
            VancSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RestoreVancSettings(VancInputOptions? options)
    {
        VancInput = (options ?? new()).Normalized();
        var wasSyncing = syncing;
        syncing = true;
        try
        {
            VancInputCheckBox.IsChecked = VancInput.Enabled;
            VancInputLine1.Value = VancInput.Line1;
            VancInputLine2.Value = VancInput.Line2;
            VancInputLine3.Value = VancInput.Line3;
        }
        finally
        {
            syncing = wasSyncing;
        }

        UpdateVancControlsState();
    }

    public void SetFormats(uint? videoFormat, uint? audioFormat, uint? audioChannels = null)
    {
        SelectedVideoFormat = videoFormat == (uint)CapturePixelFormat.Uyvy ? CapturePixelFormat.Uyvy : CapturePixelFormat.V210;
        SelectedAudioFormat = audioFormat == (uint)CaptureAudioFormat.Pcm32 ? CaptureAudioFormat.Pcm32 : CaptureAudioFormat.Pcm16;
        if (audioChannels is { } ch && CaptureAudio.IsValidChannelCount(ch))
            SelectedAudioChannels = ch;
        NormalizeSelectedAudioChannels();
        UpdateFormatSegmentVisuals();
    }

    public void SetDevices(CaptureDevice[]? devices, long? savedDeviceId, string? savedDeviceName,
        uint? savedVideoSource, uint? savedAudioSource, bool savedModeSelected, uint? savedModeId)
    {
        syncing = true;
        try
        {
            DevicePicker.ItemsSource = devices;
            if (devices is null || devices.Length == 0)
            {
                DevicePicker.SelectedItem = null;
                PopulateDeviceInputs(null);
                PopulateModeOptions(null);
                return;
            }

            var matches = devices.Where(device => savedDeviceId is { } id
                ? device.PersistentId == id : savedDeviceName == device.Name).ToArray();
            DevicePicker.SelectedItem = savedDeviceId is null && savedDeviceName is null
                ? devices.FirstOrDefault()
                : matches.Length == 1 ? matches[0] : null;

            PopulateDeviceInputs(SelectedDevice);
            if (SelectedDevice is null)
            {
                PopulateModeOptions(null);
                return;
            }

            VideoInputPicker.SelectedItem = VideoInputPicker.Items.OfType<VideoInputSource>()
                .FirstOrDefault(source => source.Id == savedVideoSource);
            AudioInputPicker.SelectedItem = AudioInputPicker.Items.OfType<AudioInputSource>()
                .FirstOrDefault(source => source.Id == savedAudioSource);
            PopulateModeOptions(savedModeSelected ? new DeckLinkModeOption("", savedModeId) : null, selectFallback: !savedModeSelected);
        }
        finally
        {
            syncing = false;
            UpdateVancControlsState();
        }
        UpdateAnalogControlsState(canEditInput);
    }

    public void ApplyLanguage(Func<string, string> localizer, CultureInfo currentCulture, bool preserveActiveRouting)
    {
        localize = localizer;
        culture = currentCulture;

        var videoSourceId = SelectedVideoSource?.Id;
        var audioSourceId = SelectedAudioSource?.Id;
        var mode = SelectedMode;

        syncing = true;
        try
        {
            RoutingSectionHeading.Text = localize("RoutingHeading");
            FormatSectionHeading.Text = localize("RecordingFormats");
            DeviceLabel.Text = localize("Device");
            AutomationProperties.SetName(DevicePicker, localize("Device"));
            RefreshLabel.Text = localize("Refresh");
            VideoSourceLabel.Text = localize("VideoSource");
            AutomationProperties.SetName(VideoInputPicker, localize("VideoSource"));
            AudioSourceLabel.Text = localize("AudioSource");
            AutomationProperties.SetName(AudioInputPicker, localize("AudioSource"));
            ModeLabel.Text = localize("Mode");
            AutomationProperties.SetName(ModePicker, localize("Mode"));
            VideoFormatLabel.Text = localize("VideoFormat");
            AudioFormatLabel.Text = localize("AudioFormat");
            AudioChannelsLabel.Text = localize("AudioChannels");
            RecordingModeHint.Text = localize("AutoRecordingHint");

            VideoFormat10Button.Content = localize("Video10Short");
            VideoFormat8Button.Content = localize("Video8Short");
            AudioFormat16Button.Content = localize("Audio16Short");
            AudioFormat32Button.Content = localize("Audio32Short");
            AudioChannels2Button.Content = string.Format(culture, localize("PreviewAudioChannels"), 2);
            AudioChannels8Button.Content = string.Format(culture, localize("PreviewAudioChannels"), 8);
            AudioChannels16Button.Content = string.Format(culture, localize("PreviewAudioChannels"), 16);
            ToolTipService.SetToolTip(VideoFormat10Button, localize("Video10"));
            ToolTipService.SetToolTip(VideoFormat8Button, localize("Video8"));
            ToolTipService.SetToolTip(AudioFormat16Button, localize("Audio16"));
            ToolTipService.SetToolTip(AudioFormat32Button, localize("Audio32"));

            VancSectionHeading.Text = localize("VancSectionHeading");
            VancScanButtonLabel.Text = localize(vancScanActive ? "VancScanCancel" : "VancScan");
            AutomationProperties.SetName(VancScanButton, VancScanButtonLabel.Text);
            VancInputCheckBox.Content = localize("CaptureVancInput");
            VancInputLine1.Header = string.Format(culture, localize("VancPictureLine"), 1);
            VancInputLine2.Header = string.Format(culture, localize("VancPictureLine"), 2);
            VancInputLine3.Header = string.Format(culture, localize("VancPictureLine"), 3);
            VancInputHint.Text = localize("VancInputHint");

            AnalogSectionHeading.Text = localize("AnalogSectionHeading");
            AnalogIreLabel.Text = localize("AnalogIreLabel");
            AnalogComponentLabel.Text = localize("AnalogComponentLabel");
            AnalogAudioLevelLabel.Text = localize("AnalogAudioLevelLabel");
            AnalogGainOverrideCheckBox.Content = localize("AnalogGainOverride");
            AnalogGainConsumerNote.Text = localize("AnalogGainConsumerNote");
            ToolTipService.SetToolTip(AnalogGainLinkButton, localize("AnalogGainLink"));
            ToolTipService.SetToolTip(AnalogGainResetButton, localize("AnalogGainReset"));

            AnalogIreDriverItem.Content = localize("AnalogDriverDefault");
            AnalogIre0Item.Content = localize("AnalogIre0");
            AnalogIre75Item.Content = localize("AnalogIre75");
            AnalogComponentDriverItem.Content = localize("AnalogDriverDefault");
            AnalogComponentSmpteItem.Content = localize("AnalogComponentSmpte");
            AnalogComponentBetacamItem.Content = localize("AnalogComponentBetacam");
            AnalogAudioDriverItem.Content = localize("AnalogDriverDefault");
            AnalogAudioProItem.Content = localize("AnalogAudioPro");
            AnalogAudioConsumerItem.Content = localize("AnalogAudioConsumer");
            SyncAnalogUiFromState(forceRefresh: true);

            if (preserveActiveRouting && SelectedDevice is not null)
            {
                PopulateDeviceInputs(SelectedDevice);
                VideoInputPicker.SelectedItem = VideoInputPicker.Items.OfType<VideoInputSource>()
                    .FirstOrDefault(source => source.Id == videoSourceId);
                AudioInputPicker.SelectedItem = AudioInputPicker.Items.OfType<AudioInputSource>()
                    .FirstOrDefault(source => source.Id == audioSourceId);
                PopulateModeOptions(mode, selectFallback: false);
            }
            else if (mode is not null)
            {
                PopulateModeOptions(mode, selectFallback: false);
            }
        }
        finally
        {
            syncing = false;
        }

        UpdateFormatSegmentVisuals();
        UpdateAnalogControlsState(canEditInput);
    }

    public void UpdateEnabledState(bool idle, bool canReopenPreview, CaptureAudioFormat? previewAudioFormat)
    {
        canEditInput = idle || canReopenPreview;
        RefreshButton.IsEnabled = idle;
        DevicePicker.IsEnabled = idle && DevicePicker.Items.Count != 0;
        VideoInputPicker.IsEnabled = canEditInput && VideoInputPicker.Items.Count != 0;
        AudioInputPicker.IsEnabled = canEditInput && AudioInputPicker.Items.Count != 0;
        ModePicker.IsEnabled = canEditInput && ModePicker.Items.Count != 0;
        VideoFormat10Button.IsEnabled = idle || (canReopenPreview && SupportsSelectedMode(CapturePixelFormat.V210));
        VideoFormat8Button.IsEnabled = idle || (canReopenPreview && SupportsSelectedMode(CapturePixelFormat.Uyvy));
        AudioFormat16Button.IsEnabled = idle || previewAudioFormat is { } input16 && CaptureAudio.SupportsRecordingFormat(input16, CaptureAudioFormat.Pcm16);
        AudioFormat32Button.IsEnabled = idle || previewAudioFormat is { } input32 && CaptureAudio.SupportsRecordingFormat(input32, CaptureAudioFormat.Pcm32);
        var supportedChannels = SupportedAudioChannelsForSelection();
        AudioChannels2Button.IsEnabled = idle;
        AudioChannels8Button.IsEnabled = idle && supportedChannels.Contains(8u);
        AudioChannels16Button.IsEnabled = idle && supportedChannels.Contains(16u);
        if (NormalizeSelectedAudioChannels())
            UpdateFormatSegmentVisuals();
        RecordingModeHint.Visibility = SelectedMode is { Id: null } ? Visibility.Visible : Visibility.Collapsed;
        UpdateAnalogControlsState(canEditInput);
        UpdateVancControlsState();
    }

    private uint[] SupportedAudioChannelsForSelection() =>
        SelectedDevice is { } device && SelectedAudioSource is { } audio
            ? CaptureAudio.SupportedChannelCounts(device.MaxAudioChannels, audio.Id)
            : [2u];

    private bool NormalizeSelectedAudioChannels()
    {
        if (SelectedDevice is not { } device || SelectedAudioSource is not { } audio)
            return false;
        var normalized = CaptureAudio.NormalizeChannels(SelectedAudioChannels, device.MaxAudioChannels, audio.Id);
        if (normalized == SelectedAudioChannels)
            return false;
        SelectedAudioChannels = normalized;
        return true;
    }

    private bool SupportsSelectedMode(CapturePixelFormat format)
    {
        if (SelectedVideoSource is not { } source || SelectedMode is not { } mode)
            return false;

        return source.SupportsMode(format, mode.Id);
    }

    public void UpdateBitrateBadge(VideoMode? mode)
    {
        if (mode is not null)
        {
            var mbps = DeckLinkCapture.EstimateRecordingBytesPerSecond(mode, SelectedVideoFormat, SelectedAudioFormat, SelectedAudioChannels) * 8 / 1_000_000d;
            BitrateBadgeText.Text = $"~{mbps:0.#} Mbps";
            BitrateBadge.Visibility = Visibility.Visible;
        }
        else
        {
            BitrateBadge.Visibility = Visibility.Collapsed;
        }
    }

    public void RefreshTheme()
    {
        UpdateFormatSegmentVisuals();
        UpdateAnalogControlsState(canEditInput);
        if (VancScanStatusBanner.Visibility == Visibility.Visible)
            ApplyVancScanStatusTheme();
    }

    private void PopulateDeviceInputs(CaptureDevice? device)
    {
        VideoInputPicker.ItemsSource = device?.VideoSources
            .Select(source => source with { Name = LocalVideoConnector(source) }).ToArray();
        AudioInputPicker.ItemsSource = device?.AudioSources
            .Select(source => source with { Name = LocalAudioConnector(source) }).ToArray();
        VideoInputPicker.SelectedIndex = -1;
        AudioInputPicker.SelectedIndex = -1;
    }

    private void PopulateModeOptions(DeckLinkModeOption? preferred, bool selectFallback = true)
    {
        List<DeckLinkModeOption> options = [];
        if (SelectedVideoSource is { } video && video.ModesFor(SelectedVideoFormat) is { Count: > 0 } modes)
        {
            if (SelectedDevice is { SupportsFormatDetection: true })
                options.Add(new(localize("Auto"), null));
            options.AddRange(modes.Select(mode => new DeckLinkModeOption(mode.Description, mode.Id)));
        }

        ModePicker.ItemsSource = options;
        ModePicker.SelectedItem = preferred is not null
            ? options.FirstOrDefault(option => option.Id == preferred.Id) ?? (selectFallback ? options.FirstOrDefault() : null)
            : selectFallback ? options.FirstOrDefault() : null;
    }

    private void UpdateFormatSegmentVisuals()
    {
        ApplySegmentState(VideoFormat10Button, SelectedVideoFormat == CapturePixelFormat.V210);
        ApplySegmentState(VideoFormat8Button, SelectedVideoFormat == CapturePixelFormat.Uyvy);
        ApplySegmentState(AudioFormat16Button, SelectedAudioFormat == CaptureAudioFormat.Pcm16);
        ApplySegmentState(AudioFormat32Button, SelectedAudioFormat == CaptureAudioFormat.Pcm32);
        ApplySegmentState(AudioChannels2Button, SelectedAudioChannels == 2);
        ApplySegmentState(AudioChannels8Button, SelectedAudioChannels == 8);
        ApplySegmentState(AudioChannels16Button, SelectedAudioChannels == 16);
    }

    private void ApplySegmentState(Button button, bool active)
    {
        var bg = StudioBrushes.Resolve(this, active ? "StudioSegmentActiveBrush" : "StudioSegmentInactiveBrush");
        var border = active ? StudioBrushes.Resolve(this, "StudioHairlineBrush") : StudioBrushes.Transparent;
        var fg = active ? StudioBrushes.Resolve(this, "StudioTextPrimaryBrush") : StudioBrushes.Resolve(this, "StudioTextSecondaryBrush");
        var weight = active ? FontWeights.SemiBold : FontWeights.Normal;
        if (!ReferenceEquals(button.Background, bg)) button.Background = bg;
        if (!ReferenceEquals(button.BorderBrush, border)) button.BorderBrush = border;
        if (!ReferenceEquals(button.Foreground, fg)) button.Foreground = fg;
        if (button.FontWeight.Weight != weight.Weight) button.FontWeight = weight;
    }

    private void UpdateAnalogControlsState(bool idle)
    {
        var device = SelectedDevice;
        var videoId = SelectedVideoSource?.Id ?? 0;
        var audioId = SelectedAudioSource?.Id ?? 0;
        var caps = device?.AnalogCapabilities ?? new AnalogInputCapabilities(false, false, false);

        var showIre = CaptureRouting.UsesCompositeSetup(videoId);
        var showComponent = CaptureRouting.UsesComponentLevels(videoId);
        var showAudioLevel = CaptureRouting.UsesAnalogAudio(audioId);
        var showGain = showAudioLevel && (caps.SupportsAnalogAudioGain || device is null || AnalogAudioGainOverride);
        var consumerLocked = AnalogAudioLevel == "Consumer";

        AnalogIreGroup.Visibility = showIre ? Visibility.Visible : Visibility.Collapsed;
        AnalogComponentGroup.Visibility = showComponent ? Visibility.Visible : Visibility.Collapsed;
        AnalogAudioLevelGroup.Visibility = showAudioLevel ? Visibility.Visible : Visibility.Collapsed;
        AnalogAudioGainGroup.Visibility = showGain ? Visibility.Visible : Visibility.Collapsed;
        AnalogInputCard.Visibility = showIre || showComponent || showAudioLevel || showGain
            ? Visibility.Visible : Visibility.Collapsed;

        AnalogIrePicker.IsEnabled = idle && (caps.SupportsAnalogVideoFlags || device is null);
        AnalogComponentPicker.IsEnabled = idle && (caps.SupportsAnalogVideoFlags || device is null);
        AnalogAudioLevelPicker.IsEnabled = idle && (caps.SupportsConsumerAudioLevels || device is null);

        var canAdjustGain = idle && !consumerLocked && (caps.SupportsAnalogAudioGain || device is null);
        AnalogGainOverrideCheckBox.IsEnabled = canAdjustGain;
        AnalogGainSlidersPanel.Visibility = AnalogAudioGainOverride && !consumerLocked
            ? Visibility.Visible : Visibility.Collapsed;
        AnalogGainConsumerNote.Visibility = consumerLocked ? Visibility.Visible : Visibility.Collapsed;
        AnalogGainLeftSlider.IsEnabled = canAdjustGain && AnalogAudioGainOverride;
        AnalogGainRightSlider.IsEnabled = canAdjustGain && AnalogAudioGainOverride;
        AnalogGainLinkButton.IsEnabled = canAdjustGain && AnalogAudioGainOverride;
        AnalogGainResetButton.IsEnabled = canAdjustGain && AnalogAudioGainOverride;
        AnalogGainLinkButton.Background = AnalogAudioGainLinked
            ? StudioBrushes.Resolve(this, "StudioSegmentActiveBrush") : StudioBrushes.Transparent;
    }

    private void SyncAnalogUiFromState(bool forceRefresh = false)
    {
        var wasSyncing = syncing;
        syncing = true;
        try
        {
            SelectComboTag(AnalogIrePicker, AnalogNtscIre, AnalogIreDriverItem, forceRefresh);
            SelectComboTag(AnalogComponentPicker, AnalogComponentLevel, AnalogComponentDriverItem, forceRefresh);
            SelectComboTag(AnalogAudioLevelPicker, AnalogAudioLevel, AnalogAudioDriverItem, forceRefresh);
            AnalogGainOverrideCheckBox.IsChecked = AnalogAudioGainOverride;
            AnalogGainLeftSlider.Value = Math.Clamp(AnalogAudioGainLeftDb, -12, 12);
            AnalogGainRightSlider.Value = Math.Clamp(AnalogAudioGainRightDb, -12, 12);
            RenderAnalogGainLabels();
        }
        finally
        {
            syncing = wasSyncing;
        }
    }

    private void RenderAnalogGainLabels()
    {
        AnalogGainLeftText.Text = FormatDb(AnalogAudioGainLeftDb);
        AnalogGainRightText.Text = FormatDb(AnalogAudioGainRightDb);
    }

    private string FormatDb(double db) =>
        db.ToString("+0.0;-0.0;0.0", culture) + " dB";

    private string LocalVideoConnector(VideoInputSource source) => source.Id switch
    {
        4 => localize("ConnectorOpticalSdi"),
        8 => localize("ConnectorComponent"),
        16 => localize("ConnectorComposite"),
        64 => localize("ConnectorEthernet"),
        128 => localize("ConnectorOpticalEthernet"),
        256 => localize("ConnectorInternal"),
        _ => source.Name
    };

    private string LocalAudioConnector(AudioInputSource source) => source.Id switch
    {
        1 => localize("ConnectorEmbedded"),
        4 => localize("ConnectorAnalog"),
        8 => localize("ConnectorXlr"),
        16 => localize("ConnectorRca"),
        32 => localize("ConnectorMicrophone"),
        64 => localize("ConnectorHeadphones"),
        _ => source.Name
    };

    private static void SelectComboTag(ComboBox picker, string tag, ComboBoxItem fallback, bool forceRefresh = false)
    {
        var target = picker.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            ?? fallback;
        if (!forceRefresh && ReferenceEquals(picker.SelectedItem, target))
            return;
        picker.SelectedIndex = -1;
        picker.SelectedItem = target;
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        RefreshDevicesRequested?.Invoke(this, EventArgs.Empty);

    private void DevicePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing)
            return;

        syncing = true;
        try
        {
            PopulateDeviceInputs(SelectedDevice);
            PopulateModeOptions(null);
        }
        finally
        {
            syncing = false;
        }
        UpdateAnalogControlsState(canEditInput);
        UpdateVancControlsState();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void VideoInputPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing)
            return;

        var currentMode = SelectedMode;
        syncing = true;
        try
        {
            PopulateModeOptions(currentMode);
        }
        finally
        {
            syncing = false;
        }
        UpdateAnalogControlsState(canEditInput);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void InputPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing)
            return;

        UpdateAnalogControlsState(canEditInput);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void VideoFormatSegment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true, Tag: string tag })
            return;

        var format = tag == "Uyvy" ? CapturePixelFormat.Uyvy : CapturePixelFormat.V210;
        if (SelectedVideoFormat == format)
            return;

        SelectedVideoFormat = format;
        var currentMode = SelectedMode;
        syncing = true;
        try
        {
            PopulateModeOptions(currentMode, selectFallback: canEditInput);
        }
        finally
        {
            syncing = false;
        }
        UpdateFormatSegmentVisuals();
        VideoFormatChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AudioFormatSegment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true, Tag: string tag })
            return;

        var format = tag == "Pcm32" ? CaptureAudioFormat.Pcm32 : CaptureAudioFormat.Pcm16;
        if (SelectedAudioFormat == format)
            return;

        SelectedAudioFormat = format;
        UpdateFormatSegmentVisuals();
        AudioFormatChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AudioChannelsSegment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true, Tag: string tag } ||
            !uint.TryParse(tag, CultureInfo.InvariantCulture, out var channels) ||
            !CaptureAudio.IsValidChannelCount(channels))
            return;

        if (SelectedAudioChannels == channels)
            return;

        SelectedAudioChannels = channels;
        UpdateFormatSegmentVisuals();
        AudioChannelsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ShowVancScanStatus(string text, bool scanning, TelemetrySeverity severity = TelemetrySeverity.Normal)
    {
        vancScanActive = scanning;
        vancScanSeverity = severity;
        VancScanButtonLabel.Text = localize(scanning ? "VancScanCancel" : "VancScan");
        AutomationProperties.SetName(VancScanButton, VancScanButtonLabel.Text);
        VancScanIcon.Visibility = scanning ? Visibility.Collapsed : Visibility.Visible;
        VancScanRing.IsActive = scanning;
        VancScanRing.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        VancScanStatusText.Text = text;
        VancScanStatusBanner.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (text.Length > 0)
            ApplyVancScanStatusTheme();
        UpdateVancControlsState();
    }

    private void ApplyVancScanStatusTheme()
    {
        var (bgKey, borderKey, fgKey) = vancScanActive
            ? ("StudioInfoSoftBrush", "StudioInfoBrush", "StudioTextPrimaryBrush")
            : vancScanSeverity switch
            {
                TelemetrySeverity.Danger => ("StudioDangerSoftBrush", "StudioDangerBrush", "StudioTextPrimaryBrush"),
                TelemetrySeverity.Caution => ("StudioCautionSoftBrush", "StudioCautionBrush", "StudioTextPrimaryBrush"),
                TelemetrySeverity.Info => ("StudioSignalLockSoftBrush", "StudioSignalLockBrush", "StudioTextPrimaryBrush"),
                _ => ("StudioPanelSecondaryBrush", "StudioHairlineBrush", "StudioTextSecondaryBrush")
            };
        VancScanStatusBanner.Background = StudioBrushes.Resolve(this, bgKey);
        VancScanStatusBanner.BorderBrush = StudioBrushes.Resolve(this, borderKey);
        VancScanStatusText.Foreground = StudioBrushes.Resolve(this, fgKey);
    }

    private void VancScan_Click(object sender, RoutedEventArgs e) => VancScanRequested?.Invoke(this, EventArgs.Empty);

    private void UpdateVancControlsState()
    {
        var canScanInput = SupportsVancScan && SelectedVideoSource is { } source && DeckLinkCapture.IsVancScanInput(source.Id);
        var supported = CanMapVancInput;
        VancCard.Visibility = canScanInput || supported ? Visibility.Visible : Visibility.Collapsed;
        VancScanGroup.Visibility = canScanInput ? Visibility.Visible : Visibility.Collapsed;
        VancScanButton.IsEnabled = vancScanActive || (canEditInput && canScanInput && HasCompleteSelection);
        VancInputGroup.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        VancInputCheckBox.IsEnabled = canEditInput && supported;
        VancInputLines.Visibility = VancInput.Enabled || showFilledVancLines ? Visibility.Visible : Visibility.Collapsed;
        VancInputLine1.IsEnabled = VancInputCheckBox.IsEnabled && VancInput.Enabled;
        VancInputLine2.IsEnabled = VancInputLine1.IsEnabled;
        VancInputLine3.IsEnabled = VancInputLine1.IsEnabled;
    }

    private void VancInput_Click(object sender, RoutedEventArgs e)
    {
        if (syncing || !VancInputCheckBox.IsEnabled)
            return;

        var enabling = VancInputCheckBox.IsChecked == true;
        RestoreVancSettings(VancInput with { Enabled = enabling });
        VancSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void VancLine_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (syncing || !canEditInput || !VancInput.Enabled)
            return;

        var options = VancInput;
        static int ReadLine(NumberBox box, int previous) =>
            double.IsFinite(box.Value) ? (int)Math.Round(box.Value) : previous;
        RestoreVancSettings(options with
        {
            Line1 = ReadLine(VancInputLine1, options.Line1),
            Line2 = ReadLine(VancInputLine2, options.Line2),
            Line3 = ReadLine(VancInputLine3, options.Line3)
        });
        if (options != VancInput)
            VancSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AnalogSetting_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing)
            return;

        if (AnalogIrePicker.SelectedItem is ComboBoxItem { Tag: string ire })
            AnalogNtscIre = ire;
        if (AnalogComponentPicker.SelectedItem is ComboBoxItem { Tag: string comp })
            AnalogComponentLevel = comp;
        AnalogSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AnalogAudioLevelPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing)
            return;

        if (AnalogAudioLevelPicker.SelectedItem is ComboBoxItem { Tag: string level })
            AnalogAudioLevel = level;
        UpdateAnalogControlsState(canEditInput);
        AnalogSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AnalogGainOverride_Click(object sender, RoutedEventArgs e)
    {
        if (syncing)
            return;

        AnalogAudioGainOverride = AnalogGainOverrideCheckBox.IsChecked == true;
        UpdateAnalogControlsState(canEditInput);
        AnalogSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AnalogGainLink_Click(object sender, RoutedEventArgs e)
    {
        AnalogAudioGainLinked = !AnalogAudioGainLinked;
        if (AnalogAudioGainLinked && Math.Abs(AnalogAudioGainLeftDb - AnalogAudioGainRightDb) > 0.01)
        {
            syncing = true;
            AnalogAudioGainRightDb = AnalogAudioGainLeftDb;
            AnalogGainRightSlider.Value = AnalogAudioGainRightDb;
            RenderAnalogGainLabels();
            syncing = false;
        }
        UpdateAnalogControlsState(canEditInput);
        AnalogSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AnalogGainReset_Click(object sender, RoutedEventArgs e)
    {
        syncing = true;
        AnalogAudioGainLeftDb = 0;
        AnalogAudioGainRightDb = 0;
        AnalogGainLeftSlider.Value = 0;
        AnalogGainRightSlider.Value = 0;
        RenderAnalogGainLabels();
        syncing = false;
        AnalogSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AnalogGainLeft_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (syncing)
            return;

        AnalogAudioGainLeftDb = Math.Round(e.NewValue * 2, MidpointRounding.AwayFromZero) / 2;
        if (AnalogAudioGainLinked)
        {
            syncing = true;
            AnalogAudioGainRightDb = AnalogAudioGainLeftDb;
            AnalogGainRightSlider.Value = AnalogAudioGainRightDb;
            syncing = false;
        }
        RenderAnalogGainLabels();
        AnalogSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AnalogGainRight_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (syncing)
            return;

        AnalogAudioGainRightDb = Math.Round(e.NewValue * 2, MidpointRounding.AwayFromZero) / 2;
        if (AnalogAudioGainLinked)
        {
            syncing = true;
            AnalogAudioGainLeftDb = AnalogAudioGainRightDb;
            AnalogGainLeftSlider.Value = AnalogAudioGainLeftDb;
            syncing = false;
        }
        RenderAnalogGainLabels();
        AnalogSettingsChanged?.Invoke(this, EventArgs.Empty);
    }
}
