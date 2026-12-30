namespace CaptureRack.Monitoring.Session;

/// <summary>Star weights of the instrument rows and columns in the native studio layout.</summary>
public readonly record struct StudioInstrumentLayout(double InputRow, double PanelRow, double PrimaryColumn, double SecondaryColumn)
{
    public bool ShowInput => InputRow > 0;
    public bool ShowPanels => PanelRow > 0;
    public int RowSpacing => ShowInput && ShowPanels ? 8 : 0;
    public int ColumnSpacing => PrimaryColumn > 0 && SecondaryColumn > 0 ? 8 : 0;

    public static StudioInstrumentLayout For(WorkspaceLayout layout)
    {
        if (!layout.ShowsInstruments) return default;
        return new(layout.ShowsRfOscilloscope ? 1 : 0, layout.RfWithoutPicture ? 1.2 : 2,
            layout.ShowsLuma ? 56 : 0, layout.ShowsLuma ? 44 : 1);
    }
}

public enum RfScopeSignal { Input, HeadSwitch, Luma, ChromaU, ChromaV, Spectrum }

public static class RfScopePresentation
{
    public static bool UsesPicture(RfScopeSignal signal) =>
        signal is RfScopeSignal.HeadSwitch or RfScopeSignal.Luma or RfScopeSignal.ChromaU or RfScopeSignal.ChromaV;

    public static bool CanSelect(RfScopeSignal signal, bool video, bool headSwitch) => signal switch
    {
        RfScopeSignal.Input or RfScopeSignal.Spectrum => true,
        RfScopeSignal.HeadSwitch => headSwitch,
        RfScopeSignal.Luma or RfScopeSignal.ChromaU or RfScopeSignal.ChromaV => video,
        _ => false
    };

    public static string AxisLimit(RfScopeSignal signal) => signal switch
    {
        RfScopeSignal.Luma => "120",
        RfScopeSignal.ChromaU or RfScopeSignal.ChromaV => "1",
        _ => "FS"
    };
}
