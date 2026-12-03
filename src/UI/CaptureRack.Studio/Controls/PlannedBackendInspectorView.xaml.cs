using Microsoft.UI.Xaml.Controls;
using CaptureRack.Monitoring.Session;

namespace CaptureRack.App.Views;

public sealed partial class PlannedBackendInspectorView : UserControl
{
    public PlannedBackendInspectorView() => InitializeComponent();

    internal void Bind(StudioSource source, Func<string, string> localize, string badgeKey, string hintKey)
    {
        SectionHeading.Text = localize("RoutingHeading");
        StatusText.Text = localize(badgeKey);
        BackendNameText.Text = localize(source.Name);
        BackendDescText.Text = localize(source.Description);
        PlannedHintText.Text = localize(hintKey);
    }
}
