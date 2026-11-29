using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.App.Controls;

public sealed partial class ToolbarComboBox : ComboBox
{
    private FrameworkElement? popupBorder;

    public ToolbarComboBox() => SizeChanged += (_, _) => MatchPopupWidth();

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        popupBorder = GetTemplateChild("PopupBorder") as FrameworkElement;
        MatchPopupWidth();
    }

    private void MatchPopupWidth()
    {
        if (popupBorder is not null && ActualWidth > 0)
            popupBorder.Width = ActualWidth;
    }
}
