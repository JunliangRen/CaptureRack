using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioPreviewPicture : Grid
{
    public StudioPreviewPicture() => InitializeComponent();

    internal Image Picture => PreviewImage;
    internal Grid Guides => SafeAreaOverlay;
    internal Grid Crop => Ntsc480GuideOverlay;
    internal Border TopBand => Ntsc480TopShade;
    internal Border BottomBand => Ntsc480BottomShade;
}
