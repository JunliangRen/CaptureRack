using CaptureRack.DeckLink;

namespace CaptureRack.App;

internal sealed record DeckLinkSettings
{
    public long? DeviceId { get; init; }
    public string? DeviceName { get; init; }
    public uint? VideoSource { get; init; }
    public uint? AudioSource { get; init; }
    public bool ModeSelected { get; init; }
    public uint? ModeId { get; init; }
    public uint? VideoFormat { get; init; }
    public uint? AudioFormat { get; init; }
    public uint AudioChannels { get; init; } = CaptureAudio.Channels;
    public string AnalogNtscIre { get; init; } = "Driver";
    public string AnalogComponentLevel { get; init; } = "Driver";
    public string AnalogAudioLevel { get; init; } = "Driver";
    public bool AnalogAudioGainOverride { get; init; }
    public double AnalogAudioGainLeftDb { get; init; }
    public double AnalogAudioGainRightDb { get; init; }
    public bool AnalogAudioGainLinked { get; init; } = true;
    public VancInputOptions VancInput { get; init; } = new();
}
