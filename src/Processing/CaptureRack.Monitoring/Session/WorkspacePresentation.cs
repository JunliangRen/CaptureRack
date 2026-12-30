using CaptureRack.App;

namespace CaptureRack.Monitoring.Session;

public enum WorkspaceLayoutMode { Focus, Split, Scopes, Spectrum, Events }
public enum SplitSecondaryInstrument { Vector, Spectrum, Events }

public readonly record struct WorkspacePresentation(WorkspaceCapabilities Capabilities, bool IsRf, bool HasLiveCapture)
{
    public bool ShowsLayoutSelector => IsRf || HasLiveCapture &&
        (Capabilities.SupportsVideoPreview || Capabilities.SupportsAudioSpectrum || Capabilities.SupportsEvents);

    public bool OffersLayout(WorkspaceLayoutMode mode) => mode switch
    {
        WorkspaceLayoutMode.Focus => IsRf || HasLiveCapture && Capabilities.SupportsVideoPreview,
        WorkspaceLayoutMode.Split => IsRf || HasLiveCapture && Capabilities.SupportsVideoPreview && Capabilities.SupportsVideoScopes,
        WorkspaceLayoutMode.Scopes => IsRf || HasLiveCapture && Capabilities.SupportsVideoScopes,
        WorkspaceLayoutMode.Spectrum => IsRf || HasLiveCapture && Capabilities.SupportsAudioSpectrum,
        WorkspaceLayoutMode.Events => HasLiveCapture && Capabilities.SupportsEvents,
        _ => false
    };

    public bool OffersSplitEvents => !IsRf && Capabilities.SupportsEvents;
    public bool OffersSplitSpectrum => IsRf || Capabilities.SupportsAudioSpectrum;

    public bool ShowsAudioMeter(double width, bool rfAudioAvailable) =>
        IsRf ? rfAudioAvailable : HasLiveCapture && Capabilities.SupportsAudioMeters && width >= 680;

    // The RF layout selection is independent of the decoder and its current tracks.
    public static WorkspaceLayoutMode ResolveRfLayout(WorkspaceLayoutMode mode) =>
        mode == WorkspaceLayoutMode.Events ? WorkspaceLayoutMode.Split : mode;

    public WorkspaceLayoutMode ResolveLayout(WorkspaceLayoutMode mode) => IsRf ? ResolveRfLayout(mode) : mode switch
    {
        WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Scopes when !Capabilities.SupportsVideoScopes => WorkspaceLayoutMode.Focus,
        WorkspaceLayoutMode.Spectrum when !Capabilities.SupportsAudioSpectrum => WorkspaceLayoutMode.Focus,
        WorkspaceLayoutMode.Events when !Capabilities.SupportsEvents => WorkspaceLayoutMode.Focus,
        _ => mode
    };

    public WorkspaceLayout Arrange(WorkspaceLayoutMode requested, SplitSecondaryInstrument splitInstrument)
    {
        var mode = ResolveLayout(requested);
        var instrument = mode switch
        {
            WorkspaceLayoutMode.Scopes => SplitSecondaryInstrument.Vector,
            WorkspaceLayoutMode.Spectrum => SplitSecondaryInstrument.Spectrum,
            WorkspaceLayoutMode.Events => SplitSecondaryInstrument.Events,
            _ => splitInstrument switch
            {
                SplitSecondaryInstrument.Spectrum when !OffersSplitSpectrum => SplitSecondaryInstrument.Vector,
                SplitSecondaryInstrument.Events when !OffersSplitEvents => SplitSecondaryInstrument.Vector,
                _ => splitInstrument
            }
        };
        return new(mode, instrument, IsRf, IsRf && !Capabilities.SupportsVideoPreview);
    }
}

public readonly record struct WorkspaceLayout(WorkspaceLayoutMode Mode, SplitSecondaryInstrument SelectedInstrument,
    bool IsRf, bool RfWithoutPicture)
{
    public bool ShowsRfOscilloscope => IsRf && Mode is WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Spectrum or WorkspaceLayoutMode.Scopes;
    public bool ShowsPreview => Mode == WorkspaceLayoutMode.Focus || Mode == WorkspaceLayoutMode.Split && !RfWithoutPicture;
    public bool ShowsInstruments => Mode != WorkspaceLayoutMode.Focus;
    public bool ShowsSplitDivider => Mode == WorkspaceLayoutMode.Split && ShowsPreview;
    public bool ShowsLuma => !RfWithoutPicture && Mode is WorkspaceLayoutMode.Split or WorkspaceLayoutMode.Scopes;
    public bool ShowsInstrumentSwitcher => !RfWithoutPicture && Mode == WorkspaceLayoutMode.Split;
    // With no RF picture the panel always shows the spectrum, regardless of the saved split preference.
    public SplitSecondaryInstrument PanelInstrument => RfWithoutPicture ? SplitSecondaryInstrument.Spectrum : SelectedInstrument;
}
