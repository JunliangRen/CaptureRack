using CaptureRack.Monitoring.Rf;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.App.Views;

public sealed partial class RfPreviewOptionsBar : UserControl
{
    private Studio.StudioRfSelectors Selectors => DecoderToolbar.Selectors;
    private Studio.StudioRfOptionsButton DecoderOptionsButton => DecoderToolbar.DecoderOptionsButton;
    private Studio.StudioRfDecoderMenu DecoderMenu => DecoderToolbar.DecoderMenu;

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

    internal bool SupportsDecoder(VHSDecode.Preview.RealtimePreviewOptions options)
    {
        if (decoderCatalog?.SampleRate != options.InputSampleRateHz)
            decoderCatalog = new RfDecoderCatalog(options.InputSampleRateHz, iq: false);
        return decoderCatalog.Supports(options);
    }

    private bool hifiFile;
    private bool binding;
    private int? pendingPreviewTypeIndex;
    private int preferredVideoPreviewTypeIndex;
    private int? fieldStepSavedMode;
    private string rfOnly = "RF";
    private Func<string, string> localize = key => key;

    internal RfPreviewType PreviewType => PreviewTypeBox.SelectedIndex switch
    {
        1 when hifiFile => RfPreviewType.VhsHifi,
        2 => BetaProfile.SelectedIndex is 1 or 3 or 4 && BetaMonitorAudio.IsChecked == true
            ? RfPreviewType.BetamaxHifi : RfPreviewType.Betamax,
        4 when VhsStandard.SelectedIndex == 2 => RfPreviewType.SecamVhs,
        4 when VhsStandard.SelectedIndex == 3 => RfPreviewType.MesecamVhs,
        4 when VhsProfile.SelectedIndex == 1 => RfPreviewType.SVhs,
        4 when VhsProfile.SelectedIndex == 2 => RfPreviewType.VhsHifi,
        int index => (RfPreviewType)Math.Max(0, index)
    };

    public bool HasOpenDropdown =>
        PreviewTypeBox.IsDropDownOpen ||
        VideoStandard.IsDropDownOpen || VhsStandard.IsDropDownOpen ||
        BetaProfile.IsDropDownOpen ||
        LdTrack.IsDropDownOpen ||
        VhsProfile.IsDropDownOpen ||
        FieldView.IsDropDownOpen ||
        Region.IsDropDownOpen;

    internal event Action? Changed;
    internal event Action? DecoderChanged;
    internal event Action? DisplayChanged;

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
    internal bool HasNtscPicture => FullscreenRenderPolicy.IsNtscRfPicture(PreviewType, StandardIndex);
    internal int FieldMode { get => FieldView.SelectedIndex; set => FieldView.SelectedIndex = Math.Clamp(value, 0, 3); }
    internal bool IsTemporaryFieldHold => fieldStepSavedMode.HasValue;
    internal bool FullRaster => Region.SelectedIndex == 1;

    internal void EnterTemporaryFieldHold(int mode)
    {
        var clamped = Math.Clamp(mode, 2, 3);
        if (fieldStepSavedMode is null && FieldView.SelectedIndex < 2)
            fieldStepSavedMode = Math.Max(0, FieldView.SelectedIndex);
        if (FieldView.SelectedIndex == clamped)
            return;
        var wasBinding = binding;
        binding = true;
        try
        {
            FieldView.SelectedIndex = clamped;
        }
        finally
        {
            binding = wasBinding;
        }
        UpdateOverrideDot();
    }

    internal bool ExitTemporaryFieldHold()
    {
        if (fieldStepSavedMode is not { } saved)
            return false;
        fieldStepSavedMode = null;
        var wasBinding = binding;
        binding = true;
        try
        {
            FieldView.SelectedIndex = Math.Clamp(saved, 0, 3);
        }
        finally
        {
            binding = wasBinding;
        }
        UpdateOverrideDot();
        return true;
    }
    internal bool RestoreCvbs => CvbsRestore.IsChecked == true;
    internal int LdAudioIndex => Math.Max(0, LdTrack.SelectedIndex);

    public RfPreviewOptionsBar()
    {
        InitializeComponent();
        void Select()
        {
            if (binding) return;
            UpdateOverrideDot();
            Changed?.Invoke();
            DecoderChanged?.Invoke();
        }
        ThreadBudget.Value = Math.Min(4, Environment.ProcessorCount);
        ThreadBudget.ValueChanged += (_, _) => Select();
        Ac3Delay.ValueChanged += (_, _) => Select();
        PreviewTypeBox.SelectionChanged += (_, _) =>
        {
            if (!binding && !hifiFile && PreviewTypeBox.SelectedIndex >= 0)
                preferredVideoPreviewTypeIndex = PreviewTypeBox.SelectedIndex;
            Select();
        };
        BetaMonitorAudio.Click += (_, _) => Select();
        BetaProfile.SelectionChanged += (_, _) => Select();
        VhsStandard.SelectionChanged += (_, _) => Select();
        VhsProfile.SelectionChanged += (_, _) => Select();
        VideoStandard.SelectionChanged += (_, _) => Select();
        Region.SelectionChanged += (_, _) =>
        {
            if (binding) return;
            UpdateOverrideDot();
            DisplayChanged?.Invoke();
        };
        FieldView.SelectionChanged += (_, _) =>
        {
            if (binding) return;
            fieldStepSavedMode = null;
            UpdateOverrideDot();
            DisplayChanged?.Invoke();
        };
        CvbsRestore.Checked += (_, _) =>
        {
            if (binding) return;
            UpdateOverrideDot();
            DecoderChanged?.Invoke();
            DisplayChanged?.Invoke();
        };
        CvbsRestore.Unchecked += (_, _) =>
        {
            if (binding) return;
            UpdateOverrideDot();
            DecoderChanged?.Invoke();
            DisplayChanged?.Invoke();
        };
        LdTrack.SelectionChanged += (_, _) =>
        {
            if (binding) return;
            Changed?.Invoke();
            DecoderChanged?.Invoke();
            DisplayChanged?.Invoke();
        };
    }

    internal void RestoreSettings(RfSettings settings)
    {
        binding = true;
        try
        {
            var (family, standard, profile) = RfDecoderCatalog.RestoreVhs(settings.PreviewTypeIndex, settings.PalPreview, settings.VhsStandardIndex, settings.VhsProfileIndex);
            pendingPreviewTypeIndex = family;
            preferredVideoPreviewTypeIndex = pendingPreviewTypeIndex.Value;
            if (PreviewTypeBox.Items.Count > 0)
            {
                PreviewTypeBox.SelectedIndex = Math.Clamp(pendingPreviewTypeIndex.Value, 0, PreviewTypeBox.Items.Count - 1);
                pendingPreviewTypeIndex = null;
            }
            VideoStandard.SelectedIndex = settings.PalPreview ? 1 : 0;
            VhsStandard.SelectedIndex = standard;
            VhsProfile.SelectedIndex = profile;
            BetaProfile.SelectedIndex = Math.Clamp(settings.BetaProfileIndex, 0, 4);
            ThreadBudget.Value = Math.Clamp(settings.PreviewDecodeThreads, 1, 64);
            Ac3Delay.Value = settings.Ac3DelayMs;
            BetaMonitorAudio.IsChecked = settings.BetaMonitorAudio;
            LdTrack.SelectedIndex = Math.Clamp(settings.LdTrackIndex, 0, 4);
            FieldView.SelectedIndex = Math.Clamp(settings.FieldViewIndex, 0, 3);
            Region.SelectedIndex = settings.FullRaster ? 1 : 0;
            CvbsRestore.IsChecked = settings.CvbsRestore;
        }
        finally
        {
            binding = false;
        }
        UpdateOverrideDot();
    }

    internal RfSettings WriteSettings(RfSettings current) => current with
    {
        PreviewTypeIndex = !hifiFile && PreviewTypeBox.IsEnabled && PreviewTypeBox.Items.Count > 0
            ? Math.Max(0, PreviewTypeBox.SelectedIndex)
            : preferredVideoPreviewTypeIndex,
        PalPreview = VideoStandard.SelectedIndex == 1,
        VhsStandardIndex = VhsStandard.SelectedIndex,
        VhsProfileIndex = RfDecoderCatalog.VhsProfileIndex(VhsProfile.SelectedIndex),
        BetaProfileIndex = Math.Max(0, BetaProfile.SelectedIndex),
        PreviewDecodeThreads = Threads,
        Ac3DelayMs = Ac3DelayMs,
        BetaMonitorAudio = BetaMonitorAudio.IsChecked == true,
        LdTrackIndex = LdAudioIndex,
        FieldViewIndex = fieldStepSavedMode ?? Math.Max(0, FieldView.SelectedIndex),
        FullRaster = FullRaster,
        CvbsRestore = RestoreCvbs
    };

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
            var items = hifiFile ? new[] { rfOnly, "VHS Hi-Fi" } : new[] { rfOnly, "CVBS", "Betamax", "LD", "VHS" };
            PreviewTypeBox.ItemsSource = items;
            PreviewTypeBox.SelectedIndex = Math.Clamp(index, 0, items.Length - 1);
        }
        finally
        {
            binding = wasBinding;
        }
    }

    internal void SelectHifiFile(bool identified, uint center)
    {
        if (!hifiFile) return;
        PreviewTypeBox.SelectedIndex = identified ? 1 : 0;
        VideoStandard.SelectedIndex = center == 1_600_000 ? 1 : 0;
    }

    internal void Update(bool canDecode, bool available, bool hifi, int rate)
    {
        var wasBinding = binding;
        binding = true;
        try
        {
            if (hifiFile != hifi)
            {
                hifiFile = hifi;
                BindTypes(hifi ? 0 : preferredVideoPreviewTypeIndex);
            }

            var enabled = available && canDecode;
            PreviewTypeBox.IsEnabled = enabled;
            if (available)
            {
                if (!canDecode && PreviewTypeBox.SelectedIndex > 0)
                    PreviewTypeBox.SelectedIndex = 0;
                else if (canDecode && !hifiFile && PreviewTypeBox.SelectedIndex == 0 && preferredVideoPreviewTypeIndex > 0 && PreviewTypeBox.Items.Count > 0)
                    PreviewTypeBox.SelectedIndex = Math.Clamp(preferredVideoPreviewTypeIndex, 0, PreviewTypeBox.Items.Count - 1);
            }

            bool showVhsProfile = !hifiFile && PreviewTypeBox.SelectedIndex == 4;
            VhsStandard.IsEnabled = enabled;
            VhsStandard.Visibility = VhsProfile.Visibility = showVhsProfile ? Visibility.Visible : Visibility.Collapsed;

            bool beta = PreviewTypeBox.SelectedIndex == 2;
            bool ld = PreviewType == RfPreviewType.LaserDisc;
            bool standardSelectable = !showVhsProfile && PreviewType != RfPreviewType.RfOnly;
            SuperVhsItem.IsEnabled = VhsHifiItem.IsEnabled = VhsStandard.SelectedIndex < 2;
            if (showVhsProfile && VhsStandard.SelectedIndex >= 2) VhsProfile.SelectedIndex = 0;
#if REALTIME_RF
            bool Supports(RfPreviewType type, int profile, int track) =>
                SupportsDecoder(
                    RfDecoderOptions.Create(type, rate, PalPreview, false, profile, track));
            if (beta && canDecode)
            {
                for (int i = 0; i < BetaProfile.Items.Count; i++)
                    ((ComboBoxItem)BetaProfile.Items[i]).IsEnabled = Supports(RfPreviewType.Betamax, i, 4);
                if (BetaProfile.SelectedItem is not ComboBoxItem { IsEnabled: true }) BetaProfile.SelectedIndex = 0;
            }
            if (ld && canDecode)
            {
                for (int i = 0; i < LdTrack.Items.Count; i++)
                    ((ComboBoxItem)LdTrack.Items[i]).IsEnabled = Supports(RfPreviewType.LaserDisc, 0, i);
                if (LdTrack.SelectedItem is not ComboBoxItem { IsEnabled: true }) LdTrack.SelectedIndex = 1;
            }
#endif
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
