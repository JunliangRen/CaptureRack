using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioInstrumentDeck : Grid
{
    public StudioInstrumentDeck() => InitializeComponent();

    public StudioRfScopeCard? ReferenceInput
    {
        get => PrimarySlot.Content as StudioRfScopeCard;
        set => PrimarySlot.Content = value;
    }

    internal void Apply(WorkspaceLayout layout, SplitSecondaryInstrument? panel = null)
    {
        var grid = StudioInstrumentLayout.For(layout);
        RfAdcRow.Height = Weight(grid.InputRow);
        VideoInstrumentsRow.Height = Weight(grid.PanelRow);
        RowSpacing = grid.RowSpacing;
        RfStage.Visibility = Visible(grid.ShowInput);
        InstrumentsHost.Visibility = Visible(grid.ShowPanels);
        PrimarySlot.Visibility = Visible(layout.ShowsLuma && ReferenceInput != null);
        if (!grid.ShowPanels) return;
        InstrumentCol0.Width = Weight(grid.PrimaryColumn);
        InstrumentCol1.Width = Weight(grid.SecondaryColumn);
        InstrumentsHost.ColumnSpacing = grid.ColumnSpacing;
        LumaCard.Visibility = Visible(layout.ShowsLuma && ReferenceInput == null);
        SplitRightSwitcher.Visibility = Visible(layout.ShowsInstrumentSwitcher && ReferenceInput == null);
        SelectPanel(panel ?? layout.PanelInstrument, layout.Mode);
    }

    internal void SelectPanel(SplitSecondaryInstrument instrument, WorkspaceLayoutMode mode)
    {
        SplitRightSwitcher.SetActive(instrument);
        VectorBody.Visibility = Visible(instrument == SplitSecondaryInstrument.Vector);
        SpectrumBody.Visibility = Visible(instrument == SplitSecondaryInstrument.Spectrum);
        EventsBody.Visibility = Visible(instrument == SplitSecondaryInstrument.Events);
        EventsToolbar.Visibility = Visible(instrument == SplitSecondaryInstrument.Events && mode == WorkspaceLayoutMode.Events);
    }

    internal void SetPanelTitle(SplitSecondaryInstrument instrument, Func<string, string> label, bool pcm = false) =>
        SecondaryInstrumentTitle.Text = label(instrument switch
        {
            SplitSecondaryInstrument.Vector => "VectorHeading",
            SplitSecondaryInstrument.Events => "EventsTab",
            _ => pcm ? "StudioPcmSpectrum" : "SpectrumTitle"
        });

    private static GridLength Weight(double weight) =>
        weight > 0 ? new GridLength(weight, GridUnitType.Star) : new GridLength(0);
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
