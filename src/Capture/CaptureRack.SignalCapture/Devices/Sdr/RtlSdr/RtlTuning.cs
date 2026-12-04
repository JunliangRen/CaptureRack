namespace CaptureRack.SignalCapture;

public sealed record RtlPreset(string Label, uint Hertz);

public static class RtlTuning
{
    public static RtlPreset[] Frequencies(string custom) =>
    [
        new("1.500 MHz (NTSC Hi-Fi)", 1_500_000), new("1.600 MHz (PAL Hi-Fi)", 1_600_000),
        new("100 MHz (FM)", 100_000_000), new("1090 MHz (ADS-B)", 1_090_000_000), new(custom, 0)
    ];

    public static RtlPreset[] Rates(string defaultFormat, string custom)
    {
        uint[] rates = [250_000, RfRecording.DefaultRtlSampleRate, 1_200_000, 1_536_000, 2_000_000, 2_048_000, 2_400_000];
        RtlPreset Choice(uint rate)
        {
            string label = $"{rate / 1e6:F3} MSPS";
            return new(rate == RfRecording.DefaultRtlSampleRate ? string.Format(defaultFormat, label) : label, rate);
        }
        return [.. rates.Select(Choice), new(custom, 0)];
    }

    // A saved custom choice stays custom even if a newer preset has the same value.
    public static RtlPreset RestorePreset(RtlPreset[] presets, long hertz, bool custom, uint fallbackHertz)
    {
        if (custom) return presets[^1];
        long desired = hertz > 0 ? hertz : fallbackHertz;
        return presets.FirstOrDefault(p => p.Hertz == desired) ?? presets[^1];
    }

    public static uint Hertz(RtlPreset? preset, double custom) =>
        preset is { Hertz: > 0 } ? preset.Hertz :
        custom is >= 1 and <= uint.MaxValue && custom == Math.Truncate(custom) ? (uint)custom : 0;

    public static string? ValidationError(uint frequency, int rate, bool realRf) =>
        frequency == 0 || rate is <= 225000 or > 3200000 or (> 300000 and <= 900000) ? "RtlInvalidTuning" :
        realRf && (2L * frequency <= rate || 2L * frequency + rate >= 8_000_000) ? "RtlUseIq" : null;

    public static RfRecording Recording(RtlSdrDevice device, uint frequency, int rate, bool realRf, RfFileFormat format) =>
        new(null, device, false, frequency, realRf, format, RtlSampleRate: rate);
}
