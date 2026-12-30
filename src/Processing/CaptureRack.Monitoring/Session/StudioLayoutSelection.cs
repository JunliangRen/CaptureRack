using CaptureRack.Core.Settings;

namespace CaptureRack.Monitoring.Session;

/// <summary>One requested layout per window. Source capabilities and fullscreen only affect presentation.</summary>
public sealed class StudioLayoutSelection
{
    public WorkspaceLayoutMode Mode { get; private set; } = WorkspaceLayoutMode.Split;
    public SplitSecondaryInstrument SplitInstrument { get; private set; } = SplitSecondaryInstrument.Vector;
    public double Ratio { get; private set; } = StudioSplitLayout.DefaultRatio;
    public string DefaultTag => Mode == WorkspaceLayoutMode.Focus ? "Focus" : "Split";
    public double SavedRatio => Math.Round(Ratio, 3);

    public event Action? Selected;
    public event Action<SplitSecondaryInstrument>? InstrumentSelected;
    public event Action? SaveRequested;

    public void Restore(DesktopPreferences preferences)
    {
        Mode = string.Equals(preferences.WorkspaceLayout, "Focus", StringComparison.OrdinalIgnoreCase)
            ? WorkspaceLayoutMode.Focus : WorkspaceLayoutMode.Split;
        Ratio = StudioSplitLayout.Normalize(preferences.SplitPreviewRatio);
    }

    public void Select(WorkspaceLayoutMode mode)
    {
        Mode = mode;
        Selected?.Invoke();
        // Instrument-only tabs map to Split on the next profile write but never trigger one.
        if (mode is WorkspaceLayoutMode.Focus or WorkspaceLayoutMode.Split)
            SaveRequested?.Invoke();
    }

    // The requested panel belongs to the window. A temporary source fallback never replaces it.
    public WorkspaceLayout Arrange(WorkspacePresentation presentation, bool fullscreen = false) =>
        presentation.Arrange(fullscreen ? WorkspaceLayoutMode.Focus : Mode, SplitInstrument);

    public void SelectInstrument(SplitSecondaryInstrument instrument)
    {
        SplitInstrument = instrument;
        InstrumentSelected?.Invoke(instrument);
    }

    public void CommitRatio(double value)
    {
        Ratio = StudioSplitLayout.Normalize(value);
        SaveRequested?.Invoke();
    }
}
