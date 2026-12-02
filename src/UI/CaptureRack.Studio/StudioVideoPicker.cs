using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioVideoPicker : ComboBox
{
    public StudioVideoPicker()
    {
        Items.Add(new ComboBoxItem { Tag = "Ffv1", Content = "FFV1" });
        Items.Add(new ComboBoxItem { Tag = "H264", Content = "H.264" });
        Items.Add(new ComboBoxItem { Tag = "H265", Content = "H.265" });
        Items.Add(new ComboBoxItem { Tag = "Av1", Content = "AV1" });
        Items.Add(new ComboBoxItem { Tag = "Mpeg2", Content = "MPEG-2" });
        Items.Add(new ComboBoxItem { Tag = "ProRes422Lt", Content = "ProRes 422 LT" });
        Items.Add(new ComboBoxItem { Tag = "ProRes422", Content = "ProRes 422" });
    }
}
