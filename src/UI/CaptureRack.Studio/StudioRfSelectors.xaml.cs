using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfSelectors : Grid
{
    public StudioRfSelectors() => InitializeComponent();

    internal ComboBox PreviewTypeBoxPart => PreviewTypeBox;
    internal ComboBox VideoStandardPart => VideoStandard;
    internal ComboBox VhsStandardPart => VhsStandard;
    internal ComboBox VhsProfilePart => VhsProfile;
    internal ComboBoxItem SuperVhsItemPart => SuperVhsItem;
    internal ComboBoxItem VhsHifiItemPart => VhsHifiItem;
    internal ComboBox BetaProfilePart => BetaProfile;
    internal ComboBoxItem BetaHifiItemPart => BetaHifiItem;
    internal ComboBox LdTrackPart => LdTrack;
    internal ComboBoxItem LdAnalogItemPart => LdAnalogItem;
    internal ComboBoxItem LdPcmItemPart => LdPcmItem;
    internal ComboBoxItem LdDtsItemPart => LdDtsItem;
    internal ComboBoxItem LdAc3ItemPart => LdAc3Item;
    internal ComboBoxItem LdSilentItemPart => LdSilentItem;
}
