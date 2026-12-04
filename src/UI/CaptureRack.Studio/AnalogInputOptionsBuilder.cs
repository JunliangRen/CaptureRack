using CaptureRack.DeckLink;

namespace CaptureRack.App;

public static class AnalogInputOptionsBuilder
{
    public static AnalogInputOptions Build(
        string? ntscIre,
        string? componentLevel,
        string? audioLevel,
        bool gainOverride,
        double gainLeftDb,
        double gainRightDb) => new()
        {
            NtscIre = ntscIre switch
            {
                "Ire0" => AnalogNtscIreMode.Ire0,
                "Ire75" => AnalogNtscIreMode.Ire75,
                _ => AnalogNtscIreMode.Driver
            },
            ComponentLevel = componentLevel switch
            {
                "Smpte" => AnalogComponentLevelMode.Smpte,
                "Betacam" => AnalogComponentLevelMode.Betacam,
                _ => AnalogComponentLevelMode.Driver
            },
            AudioLevel = audioLevel switch
            {
                "Pro" => AnalogAudioLevelMode.Pro,
                "Consumer" => AnalogAudioLevelMode.Consumer,
                _ => AnalogAudioLevelMode.Driver
            },
            GainLeftDb = gainOverride ? Math.Clamp(gainLeftDb, -12, 12) : null,
            GainRightDb = gainOverride ? Math.Clamp(gainRightDb, -12, 12) : null
        };
}
