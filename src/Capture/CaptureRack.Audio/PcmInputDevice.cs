using CaptureRack.Core;

namespace CaptureRack.Audio;

public sealed record PcmInputDevice(string Id, string Name, int Rate, int Channels, int Bits)
{
    public CaptureAudioInfo Format => new("PCM", Bits, Rate, Channels, (long)Bits * Rate * Channels);
}
