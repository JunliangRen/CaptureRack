using CaptureRack.App;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfDecoderToolbar : UserControl
{
    private ComboBox PreviewTypeBox => Selectors.PreviewTypeBoxPart;
    private ComboBox VideoStandard => Selectors.VideoStandardPart;
    private ComboBox VhsStandard => Selectors.VhsStandardPart;
    private ComboBox VhsProfile => Selectors.VhsProfilePart;
    private ComboBoxItem SuperVhsItem => Selectors.SuperVhsItemPart;
    private ComboBoxItem VhsHifiItem => Selectors.VhsHifiItemPart;
    private ComboBox BetaProfile => Selectors.BetaProfilePart;
    private ComboBoxItem BetaHifiItem => Selectors.BetaHifiItemPart;
    private ComboBox LdTrack => Selectors.LdTrackPart;
    private ComboBoxItem LdAnalogItem => Selectors.LdAnalogItemPart;
    private ComboBoxItem LdPcmItem => Selectors.LdPcmItemPart;
    private ComboBoxItem LdDtsItem => Selectors.LdDtsItemPart;
    private ComboBoxItem LdAc3Item => Selectors.LdAc3ItemPart;
    private ComboBoxItem LdSilentItem => Selectors.LdSilentItemPart;

    private CheckBox BetaMonitorAudio => DecoderMenu.BetaMonitorAudioPart;
    private StackPanel FieldViewPanel => DecoderMenu.FieldViewPanelPart;

    private ComboBox FieldView => DecoderMenu.FieldViewPart;

    private StackPanel RegionPanel => DecoderMenu.RegionPanelPart;

    private ComboBox Region => DecoderMenu.RegionPart;

    private NumberBox ThreadBudget => DecoderMenu.ThreadBudgetPart;
    private NumberBox Ac3Delay => DecoderMenu.Ac3DelayPart;
    private CheckBox CvbsRestore => DecoderMenu.CvbsRestorePart;

    private RfDecoderCatalog? decoderCatalog;

    internal RfDecoderCatalog BindInput(RfSourceKind source, RfPlaybackFile? file, int hardwareRate,
        bool available, RfPlaybackFile? openedFile = null)
    {
        var catalog = RfDecoderCatalog.ForSource(source, file, hardwareRate, decoderCatalog);
        decoderCatalog = catalog;
        Update(catalog.HasModes, available, catalog.AudioOnly, catalog.SampleRate, openedFile);
        return catalog;
    }

    internal bool HasDecoderModes => decoderCatalog?.HasModes == true;

    internal bool SupportsDecoder(VHSDecode.Preview.RealtimePreviewOptions options) =>
        decoderCatalog?.Supports(options) == true;

    private bool hifiFile;
    private bool binding;
    private int? pendingPreviewTypeIndex;
    private int preferredVideoPreviewTypeIndex;
    private readonly RfFieldHold fieldHold = new();
    private string rfOnly = "RF";
    private Func<string, string> localize = key => key;

    private RfDecoderSelection Selection => new(PreviewTypeBox.SelectedIndex, StandardIndex, VhsProfile.SelectedIndex,
        BetaProfileIndex, LdAudioIndex, BetaMonitorAudio.IsChecked == true, hifiFile);
    internal RfPreviewType PreviewType => Selection.Type;

    internal VHSDecode.Preview.RealtimePreviewOptions Options(RfPreviewType type, int rate) =>
        Selection.Options(type, rate, RestoreCvbs, Threads, Ac3DelayMs);

    internal RfDecoderMode? SelectedMode()
    {
        if (!PreviewTypeBox.IsEnabled || PreviewType == RfPreviewType.RfOnly || decoderCatalog is not { } catalog) return null;
        var options = Options(PreviewType, catalog.SampleRate);
        return catalog.Find(options) is { } mode ? mode with { Options = options } : null;
    }

    public bool HasOpenDropdown =>
        PreviewTypeBox.IsDropDownOpen ||
        VideoStandard.IsDropDownOpen || VhsStandard.IsDropDownOpen ||
        BetaProfile.IsDropDownOpen ||
        LdTrack.IsDropDownOpen ||
        VhsProfile.IsDropDownOpen ||
        FieldView.IsDropDownOpen ||
        Region.IsDropDownOpen;

    internal event Action? Changed;
    internal event Action<bool>? DecoderChanged;
    internal event Action<bool>? DisplayChanged;

    internal string AudioTrackLabel => PreviewType switch
    {
        RfPreviewType.VhsHifi => "VHS Hi-Fi",
        RfPreviewType.BetamaxHifi => (BetaProfile.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? localize("RfBetamaxHifiLabel"),
        _ => (LdTrack.SelectedItem as ComboBoxItem)?.Content as string ?? "LD"
    };

    internal int Threads => RfDecoderOptions.ThreadCount(ThreadBudget.Value);
    internal int Ac3DelayMs => RfDecoderOptions.Ac3DelayMilliseconds(Ac3Delay.Value);
    internal int BetaProfileIndex => Math.Max(0, BetaProfile.SelectedIndex);
    internal bool HasAudio => PreviewType.HasAudio(LdAudioIndex);
    private int StandardIndex => (PreviewTypeBox.SelectedIndex == 4 ? VhsStandard : VideoStandard).SelectedIndex;
    internal bool PalPreview => StandardIndex == 1;
    internal int FieldMode { get => FieldView.SelectedIndex; set => FieldView.SelectedIndex = Math.Clamp(value, 0, 3); }
    internal bool IsTemporaryFieldHold => fieldHold.IsTemporary;
    internal bool FullRaster => Region.SelectedIndex == 1;

    internal void EnterTemporaryFieldHold(int mode) =>
        SetHeldView(fieldHold.Step(FieldMode, mode));

    internal bool ExitTemporaryFieldHold()
    {
        if (fieldHold.Release() is not { } saved) return false;
        SetHeldView(saved);
        return true;
    }

    private void SetHeldView(int mode)
    {
        if (FieldMode == mode) return;
        var wasBinding = binding;
        binding = true;
        try { FieldMode = mode; }
        finally { binding = wasBinding; }
        UpdateOverrideDot();
    }

    internal bool RestoreCvbs => CvbsRestore.IsChecked == true;
    internal int LdAudioIndex => Math.Max(0, LdTrack.SelectedIndex);

    public StudioRfDecoderToolbar()
    {
        InitializeComponent();
        void Select(bool trackChanged)
        {
            if (binding) return;
            UpdateOverrideDot();
            Changed?.Invoke();
            DecoderChanged?.Invoke(trackChanged);
        }
        ThreadBudget.Value = Math.Min(4, Environment.ProcessorCount);
        ThreadBudget.ValueChanged += (_, _) => Select(false);
        Ac3Delay.ValueChanged += (_, _) => Select(false);
        PreviewTypeBox.SelectionChanged += (_, _) =>
        {
            if (!binding && !hifiFile && PreviewTypeBox.SelectedIndex >= 0)
                preferredVideoPreviewTypeIndex = PreviewTypeBox.SelectedIndex;
            Select(true);
        };
        BetaMonitorAudio.Checked += (_, _) => Select(false);
        BetaMonitorAudio.Unchecked += (_, _) => Select(false);
        BetaProfile.SelectionChanged += (_, _) => Select(true);
        VhsStandard.SelectionChanged += (_, _) => Select(true);
        VhsProfile.SelectionChanged += (_, _) => Select(true);
        VideoStandard.SelectionChanged += (_, _) => Select(true);
        Region.SelectionChanged += (_, _) =>
        {
            if (binding) return;
            UpdateOverrideDot();
            DisplayChanged?.Invoke(false);
        };
        FieldView.SelectionChanged += (_, _) =>
        {
            if (binding) return;
            fieldHold.Release();
            UpdateOverrideDot();
            DisplayChanged?.Invoke(true);
        };
        CvbsRestore.Checked += RestoreChanged;
        CvbsRestore.Unchecked += RestoreChanged;
        void RestoreChanged(object sender, RoutedEventArgs e)
        {
            if (binding) return;
            UpdateOverrideDot();
            DecoderChanged?.Invoke(false);
            DisplayChanged?.Invoke(false);
        }
        LdTrack.SelectionChanged += (_, _) =>
        {
            if (binding) return;
            Changed?.Invoke();
            DecoderChanged?.Invoke(true);
            DisplayChanged?.Invoke(false);
        };
    }

    internal void Bind(Func<string, string> labels)
    {
        localize = labels;
        int index = pendingPreviewTypeIndex ?? Math.Max(0, PreviewTypeBox.SelectedIndex);
        pendingPreviewTypeIndex = null;
        rfOnly = labels("RfOnly");

        ToolTipService.SetToolTip(PreviewTypeBox, labels("RfPreviewType"));
        AutomationProperties.SetName(PreviewTypeBox, labels("RfPreviewType"));
        ToolTipService.SetToolTip(VideoStandard, labels("RfStandardLabel"));
        AutomationProperties.SetName(VideoStandard, labels("RfStandardLabel"));
        ToolTipService.SetToolTip(VhsStandard, labels("RfStandardLabel"));
        ToolTipService.SetToolTip(VhsProfile, labels("RfTrackLabel"));
        ToolTipService.SetToolTip(BetaProfile, labels("RfTrackLabel"));
        AutomationProperties.SetName(BetaProfile, labels("RfTrackLabel"));
        ToolTipService.SetToolTip(LdTrack, labels("RfTrackLabel"));
        AutomationProperties.SetName(LdTrack, labels("RfTrackLabel"));

        DecoderMenu.ApplyLanguage(labels);
        DecoderOptionsButton.Label = labels("RfDecoderOptionsButton");
        AutomationProperties.SetName(VhsStandard, labels("RfStandardLabel"));

        AutomationProperties.SetName(VhsProfile, labels("RfTrackLabel"));

        binding = true;
        try
        {
            BetaHifiItem.Content = labels("RfBetamaxHifiLabel");
            LdSilentItem.Content = labels("RfVideoOnlyTrack");
            LdAnalogItem.Content = labels("RfLdAnalog");
            LdPcmItem.Content = labels("RfLdDigitalPcm");
            LdDtsItem.Content = labels("RfLdDts");
            LdAc3Item.Content = labels("RfLdAc3");

            // Refresh closed ComboBox text presenters after Content updates.
            RefreshComboDisplay(BetaProfile);
            RefreshComboDisplay(LdTrack);
            RefreshComboDisplay(FieldView);
            RefreshComboDisplay(Region);
            BindTypes(index);
        }
        finally
        {
            binding = false;
        }
        UpdateOverrideDot();
    }

    private static void RefreshComboDisplay(ComboBox box)
    {
        var idx = box.SelectedIndex;
        if (idx >= 0)
        {
            box.SelectedIndex = -1;
            box.SelectedIndex = idx;
        }
    }

    private void BindTypes(int index)
    {
        var wasBinding = binding;
        binding = true;
        try
        {
            string[] items = hifiFile ? [rfOnly, "VHS Hi-Fi"] : [rfOnly, "CVBS", "Betamax", "LD", "VHS"];
            PreviewTypeBox.ItemsSource = items;
            PreviewTypeBox.SelectedIndex = Math.Clamp(index, 0, items.Length - 1);
        }
        finally
        {
            binding = wasBinding;
        }
    }

    internal void Update(bool canDecode, bool available, bool hifi, int rate, RfPlaybackFile? openedFile = null)
    {
        var wasBinding = binding;
        bool fileSelectionChanged = false;
        binding = true;
        try
        {
            if (hifiFile != hifi)
            {
                hifiFile = hifi;
                BindTypes(hifi ? 0 : preferredVideoPreviewTypeIndex);
            }

            if (openedFile != null && hifi)
            {
                int family = openedFile.IsHifiRecording ? 1 : 0;
                int standard = openedFile.CenterFrequency == 1_600_000 ? 1 : 0;
                fileSelectionChanged = PreviewTypeBox.SelectedIndex != family || VideoStandard.SelectedIndex != standard;
                PreviewTypeBox.SelectedIndex = family;
                VideoStandard.SelectedIndex = standard;
            }

            var enabled = available && canDecode;
            PreviewTypeBox.IsEnabled = enabled;
            int selected = PreviewTypeBox.SelectedIndex;
            int effective = RfDecoderSelection.ResolveFamily(selected, preferredVideoPreviewTypeIndex,
                PreviewTypeBox.Items.Count, available, canDecode, hifiFile);
            if (effective != selected) PreviewTypeBox.SelectedIndex = effective;

            bool showVhsProfile = !hifiFile && PreviewTypeBox.SelectedIndex == 4;
            VhsStandard.IsEnabled = enabled;
            VhsStandard.Visibility = VhsProfile.Visibility = showVhsProfile ? Visibility.Visible : Visibility.Collapsed;

            bool beta = PreviewTypeBox.SelectedIndex == 2;
            bool ld = PreviewType == RfPreviewType.LaserDisc;
            bool standardSelectable = !showVhsProfile && PreviewType != RfPreviewType.RfOnly;
            SuperVhsItem.IsEnabled = VhsHifiItem.IsEnabled = VhsStandard.SelectedIndex < 2;
            if (showVhsProfile && VhsStandard.SelectedIndex >= 2) VhsProfile.SelectedIndex = 0;
            if (canDecode && (beta || ld))
            {
                // A restored profile may use a different clock than the currently bound source.
                var profiles = RfDecoderCatalog.ForRate(rate, false, decoderCatalog);
                var choices = beta ? BetaProfile : LdTrack;
                for (int i = 0; i < choices.Items.Count; i++)
                {
                    var options = beta
                        ? RfDecoderOptions.Create(RfPreviewType.Betamax, rate, PalPreview, false, i, 4)
                        : RfDecoderOptions.Create(RfPreviewType.LaserDisc, rate, PalPreview, false, 0, i);
                    ((ComboBoxItem)choices.Items[i]).IsEnabled = profiles.Supports(options);
                }
                if (choices.SelectedItem is not ComboBoxItem { IsEnabled: true }) choices.SelectedIndex = beta ? 0 : 1;
            }
            Ac3Delay.Visibility = ld && LdAudioIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            BetaMonitorAudio.Visibility = beta && BetaProfileIndex is 1 or 3 or 4 ? Visibility.Visible : Visibility.Collapsed;
            BetaMonitorAudio.IsEnabled = enabled;
            bool showFieldAndRegion = !hifiFile && canDecode && PreviewType.HasPicture();
            bool showCvbs = PreviewType == RfPreviewType.VideoOnly;

            FieldViewPanel.Visibility = showFieldAndRegion ? Visibility.Visible : Visibility.Collapsed;
            RegionPanel.Visibility = showFieldAndRegion ? Visibility.Visible : Visibility.Collapsed;
            CvbsRestore.Visibility = showCvbs ? Visibility.Visible : Visibility.Collapsed;

            VideoStandard.Visibility = standardSelectable ? Visibility.Visible : Visibility.Collapsed;
            LdTrack.Visibility = PreviewType == RfPreviewType.LaserDisc ? Visibility.Visible : Visibility.Collapsed;
            BetaProfile.Visibility = PreviewTypeBox.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;

            bool hasSecondaryOptions = canDecode && PreviewType != RfPreviewType.RfOnly;
            DecoderOptionsButton.IsEnabled = enabled && hasSecondaryOptions;

            BetaProfile.IsEnabled = VideoStandard.IsEnabled = CvbsRestore.IsEnabled =
                VhsProfile.IsEnabled = FieldView.IsEnabled = Region.IsEnabled = LdTrack.IsEnabled = enabled;
        }
        finally
        {
            binding = wasBinding;
        }

        UpdateOverrideDot();
        if (fileSelectionChanged && !wasBinding)
        {
            Changed?.Invoke();
            DecoderChanged?.Invoke(true);
        }
    }

    private void UpdateOverrideDot()
    {
        var defaultThreads = Math.Min(4, Environment.ProcessorCount);
        var custom = (FieldViewPanel.Visibility == Visibility.Visible && FieldView.SelectedIndex > 0) ||
            (RegionPanel.Visibility == Visibility.Visible && Region.SelectedIndex > 0) ||
            (CvbsRestore.Visibility == Visibility.Visible && CvbsRestore.IsChecked == true) ||
            (BetaMonitorAudio.Visibility == Visibility.Visible && BetaMonitorAudio.IsChecked != true) ||
            (Ac3Delay.Visibility == Visibility.Visible && Ac3DelayMs != 128) ||
            (DecoderOptionsButton.IsEnabled && Threads != defaultThreads);
        DecoderOptionsButton.HasOverrides = custom;
    }
}
