namespace CaptureRack.Monitoring.Session;

public enum StudioSourceSupport { Shared, Native, Planned }

public sealed record StudioSource(string Id, string Name, string Description, string Icon, StudioSourceSupport Support);

public static class StudioSourceCatalog
{
    public static readonly StudioSource DeckLink = new("blackmagic.decklink", "BackendDeckLinkName", "BackendDeckLinkDesc", "\uE714", StudioSourceSupport.Native);
    public static readonly StudioSource TestSignal = new("builtin.test-signal", "BackendTestSignalName", "BackendTestSignalDesc", "\uE7F4", StudioSourceSupport.Shared);
    public static readonly StudioSource DirectShow = new("windows.directshow", "BackendDirectShowName", "BackendDirectShowDesc", "\uE722", StudioSourceSupport.Native);
    public static readonly StudioSource FireWire = new("windows.firewire", "BackendFireWireName", "BackendFireWireDesc", "\uE88E", StudioSourceSupport.Native);
    public static readonly StudioSource Rf = new("windows.signalcapture", "BackendRfName", "BackendRfDesc", "\uE959", StudioSourceSupport.Shared);
    public static readonly StudioSource Audio = new("windows.audio", "BackendAudioName", "BackendAudioDesc", "\uE720", StudioSourceSupport.Planned);
    public static IReadOnlyList<StudioSource> All { get; } = Array.AsReadOnly(new[] { DeckLink, TestSignal, DirectShow, FireWire, Rf, Audio });
}
