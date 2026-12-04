using CaptureRack.Monitoring.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioPreviewPicture : Grid
{
    public StudioPreviewPicture() => InitializeComponent();

    internal PreviewGuideLayout ApplyGuides(double width, double height, PreviewRaster? raster,
        bool hasPicture, bool safeArea, bool crop)
    {
        var layout = PreviewGeometry.MeasureGuides(width, height, raster);
        var (left, top, right, bottom) = layout.ActiveInsets;
        SafeAreaOverlay.Margin = new Thickness(left, top, right, bottom);
        var visible = layout.VisibleLayers(hasPicture, safeArea, crop);
        SafeAreaOverlay.Visibility = visible.SafeArea ? Visibility.Visible : Visibility.Collapsed;
        Ntsc480GuideOverlay.Visibility = visible.Crop ? Visibility.Visible : Visibility.Collapsed;
        if (visible.Crop)
        {
            Ntsc480TopShade.Height = layout.CropHeights.Top;
            Ntsc480BottomShade.Height = layout.CropHeights.Bottom;
        }
        return layout;
    }

    internal void ClearGuides() => ApplyGuides(0, 0, null, false, false, false);

    internal Image Picture => PreviewImage;
    internal Grid Guides => SafeAreaOverlay;
    internal Grid Crop => Ntsc480GuideOverlay;
    internal Border TopBand => Ntsc480TopShade;
    internal Border BottomBand => Ntsc480BottomShade;
}
