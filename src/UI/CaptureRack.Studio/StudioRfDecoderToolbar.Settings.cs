using CaptureRack.App;
using CaptureRack.Monitoring.Rf;

namespace CaptureRack.Studio;

public sealed partial class StudioRfDecoderToolbar
{
    internal bool HasNtscPicture => PreviewType.IsNtscPicture(StandardIndex);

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
}
