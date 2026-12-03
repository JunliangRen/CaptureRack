using CaptureRack.App;
using CaptureRack.Monitoring.Rf;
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

    internal RfDecoderCatalog Catalog(int rate) => decoderCatalog?.SampleRate == rate
        ? decoderCatalog : decoderCatalog = new RfDecoderCatalog(rate, iq: false);

    internal bool SupportsDecoder(VHSDecode.Preview.RealtimePreviewOptions options) =>
        Catalog(options.InputSampleRateHz).Supports(options);

    private bool hifiFile;
    private bool binding;
    private int? pendingPreviewTypeIndex;
    private int preferredVideoPreviewTypeIndex;
    private int? fieldStepSavedMode;
    private string rfOnly = "RF";
    private Func<string, string> localize = key => key;

    private RfDecoderSelection Selection => new(PreviewTypeBox.SelectedIndex, StandardIndex, VhsProfile.SelectedIndex,
        BetaProfileIndex, LdAudioIndex, BetaMonitorAudio.IsChecked == true, hifiFile);
    internal RfPreviewType PreviewType => Selection.Type;

    internal VHSDecode.Preview.RealtimePreviewOptions Options(RfPreviewType type, int rate) =>
        Selection.Options(type, rate, RestoreCvbs, Threads, Ac3DelayMs);

    internal RfDecoderMode? SelectedMode(int rate)
    {
        if (!PreviewTypeBox.IsEnabled || PreviewType == RfPreviewType.RfOnly) return null;
        var options = Options(PreviewType, rate);
        return Catalog(rate).Find(options) is { } mode ? mode with { Options = options } : null;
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
            fieldStepSavedMode = null;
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
