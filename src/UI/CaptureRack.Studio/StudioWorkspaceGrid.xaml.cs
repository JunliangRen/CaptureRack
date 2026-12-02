using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioWorkspaceGrid : Grid
{
    public StudioWorkspaceGrid() => InitializeComponent();

    internal ColumnDefinition InspectorColumn => InspectorDockColumn;
}
