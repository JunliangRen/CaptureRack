using CaptureRack.Monitoring.Rf;

// Preserve the public WinUI contract for existing callers.
namespace CaptureRack.App;

public sealed record WorkspaceCapabilities(
    bool SupportsVideoPreview,
    bool SupportsVideoScopes,
    bool SupportsAudioMeters,
    bool SupportsAudioSpectrum,
    bool SupportsEvents,
    bool SupportsPreviewDisplayOptions,
    bool SupportsLocalAudioMonitor,
    bool SupportsTransportControl,
    bool SupportsStandaloneAudioOverlay)
{
    public static WorkspaceCapabilities DeckLink { get; } = new(true, true, true, true, true, true, true, true, false);
    public static WorkspaceCapabilities TestSignal { get; } = DeckLink with { SupportsTransportControl = false };
    public static WorkspaceCapabilities DecodedMedia { get; } = TestSignal with { SupportsEvents = false };
    public static WorkspaceCapabilities Rf { get; } = new(false, false, false, true, true, false, false, true, true);
    public static WorkspaceCapabilities PlannedAudio { get; } = new(false, false, true, true, true, false, true, false, false);

    public WorkspaceCapabilities WithDecodedTracks(bool picture, bool audio) => this with
    {
        SupportsVideoPreview = picture,
        SupportsVideoScopes = picture,
        SupportsPreviewDisplayOptions = picture,
        SupportsAudioMeters = audio,
        SupportsAudioSpectrum = audio,
        SupportsLocalAudioMonitor = audio
    };

    public WorkspaceCapabilities WithRfMode(RfPreviewType mode, int laserDiscTrack) => this with
    {
        SupportsLocalAudioMonitor = mode.HasAudio(laserDiscTrack),
        SupportsVideoPreview = mode.HasPicture(),
        SupportsVideoScopes = true,
        SupportsPreviewDisplayOptions = mode != RfPreviewType.VhsHifi,
        SupportsEvents = false
    };
}
